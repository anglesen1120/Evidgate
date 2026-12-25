// The agent's host directories for jobs: one per job under one root only the agent can use. Job code
// writes into these, so nothing here follows a link it finds, and what cannot be removed is moved aside
// rather than reused or left where the next job would find it.
import { chmod, lstat, mkdir, readdir, rename, rmdir } from 'node:fs/promises';
import { join } from 'node:path';

import {
  acquireSpoolLock,
  CliError,
  errnoName,
  releaseSpoolLock,
  type HeldSpoolLock,
} from '@evidgate/cli/shared';

import { uuidPattern } from '../claim.js';
import type { Log } from '../log.js';
import { removeTree } from './tree.js';
import { maxUnsent, type JobDirectories, type Workspace } from './types.js';

const quarantineName = 'quarantine';
const spoolName = 'spool';
const outboundName = 'outbound';
const unsentName = 'unsent';

export interface Workspaces {
  /** A fresh, empty directory for the job. A directory already there is moved aside, never reused. */
  create(jobId: string): Promise<Workspace>;
  /** Opens the job's raw spool and outbound directories, each fresh and empty. */
  openJob(jobId: string): Promise<JobDirectories>;
  /** Removes what an earlier run left: workspaces and spools, moving outbound copies to unsent. */
  removeLeftovers(): Promise<void>;
  /** Lets go of the root. */
  close(): Promise<void>;
}

export interface WorkspaceOptions {
  readonly root: string;
  /** The user the agent runs as; the root must belong to it. */
  readonly uid: number;
  readonly log: Log;
  /** Replaces the deletion, so a spec can make it fail. */
  readonly removeDirectory?: (path: string) => Promise<void>;
}

function refused(problem: string, hint: string, code = 'workspace_root_refused'): CliError {
  return new CliError(problem, { code, hint });
}

/** A missing root is fine. An existing one must be the agent's own, and closed to everyone else. */
export async function checkWorkspaceRoot(root: string, uid: number): Promise<void> {
  let info;
  try {
    info = await lstat(root);
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return;
    }
    throw refused(
      `${root} cannot be inspected (${errnoName(error)})`,
      'fix the path or its permissions',
    );
  }
  if (info.isSymbolicLink() || !info.isDirectory()) {
    throw refused(`${root} is not a real directory`, 'use a real directory, not a link or a file');
  }
  if (process.platform === 'win32') {
    return;
  }
  if (info.uid !== uid) {
    throw refused(`${root} belongs to user ${info.uid}, not ${uid}`, `run chown ${uid} on it`);
  }
  if ((info.mode & 0o077) !== 0) {
    const mode = (info.mode & 0o777).toString(8).padStart(4, '0');
    throw refused(`${root} is open to group or others (mode ${mode})`, 'run chmod 700 on it');
  }
}

export async function openWorkspaces(options: WorkspaceOptions): Promise<Workspaces> {
  const { root, uid, log } = options;
  const removeDirectory = options.removeDirectory ?? removeTree;
  await checkWorkspaceRoot(root, uid);
  await mkdir(root, { recursive: true, mode: 0o700 });
  // The umask can narrow the mode given at creation but never widen it; a root that already existed
  // was checked above, and this one pins what mkdir made.
  await chmod(root, 0o700);
  await checkWorkspaceRoot(root, uid);
  const lock = await takeLock(root);

  let closed = false;
  return {
    async create(jobId) {
      if (!uuidPattern.test(jobId) || jobId !== jobId.toLowerCase()) {
        throw new CliError('A job id must be a lower-case UUID', { code: 'invalid_job_id' });
      }
      const directory = join(root, jobId);
      if (await exists(directory)) {
        let moved = false;
        try {
          moved = await moveAside(root, jobId, jobId);
        } catch {
          // Reported below as a stuck root.
        }
        if (!moved) {
          throw refused(
            'A directory of an earlier job could not be moved aside',
            'check the workspace root',
            'workspace_stuck',
          );
        }
        log('workspace_quarantined', { job_id: jobId, code: 'already_exists' });
      }
      await mkdir(directory, { mode: 0o700 });
      await chmod(directory, 0o700);
      let mounted = false;
      return {
        jobId,
        directory,
        abandon: () => {
          mounted = true;
        },
        // A directory a container may still write is moved aside, never walked.
        dispose: () =>
          disposeDirectory(root, jobId, jobId, mounted ? undefined : removeDirectory, log),
      };
    },
    async openJob(jobId) {
      checkJobId(jobId);
      await ensurePrivateDirectory(join(root, spoolName));
      await ensurePrivateDirectory(join(root, outboundName));
      const spoolDirectory = join(root, spoolName, jobId);
      const outboundDirectory = join(root, outboundName, jobId);
      const made: string[] = [];
      try {
        for (const directory of [spoolDirectory, outboundDirectory]) {
          await mkdir(directory, { mode: 0o700 });
          made.push(directory);
          await chmod(directory, 0o700);
        }
      } catch (error) {
        // Only what this call made, still empty, so that the same job can be opened again.
        for (const directory of made) {
          await rmdir(directory).catch(() => undefined);
        }
        if (errnoName(error) === 'EEXIST') {
          throw refused(
            'A directory of an earlier job is still there',
            'stop the other agent or restart to clear what it left',
            'workspace_stuck',
          );
        }
        throw error;
      }
      return {
        jobId,
        spoolDirectory,
        outboundDirectory,
        release: (options) => releaseJob(root, jobId, options, removeDirectory, log),
      };
    },
    async removeLeftovers() {
      const names = await entries(root);
      for (const name of names.filter(isJobId)) {
        await disposeDirectory(root, name, name, removeDirectory, log);
      }
      for (const name of await entries(join(root, spoolName))) {
        await disposeDirectory(
          root,
          join(spoolName, name),
          `${spoolName}-${name}`,
          removeDirectory,
          log,
        );
      }
      for (const name of await entries(join(root, outboundName))) {
        if (isJobId(name)) {
          await keepOutbound(root, name, 0, removeDirectory, log);
        } else {
          await disposeDirectory(
            root,
            join(outboundName, name),
            `${outboundName}-${name}`,
            removeDirectory,
            log,
          );
        }
      }
      await pruneUnsent(root, removeDirectory, log);
    },
    async close() {
      if (closed) {
        return;
      }
      closed = true;
      await releaseSpoolLock(lock);
    },
  };
}

async function disposeDirectory(
  root: string,
  relative: string,
  key: string,
  remove: ((path: string) => Promise<void>) | undefined,
  log: Log,
): Promise<void> {
  if (remove !== undefined) {
    try {
      await remove(join(root, relative));
      return;
    } catch {
      // Not removable: it goes to quarantine below, where nothing uses it again.
    }
  }
  try {
    if (await moveAside(root, relative, key)) {
      const code = remove === undefined ? 'still_mounted' : 'remove_failed';
      log('workspace_quarantined', { job_id: key, code });
      return;
    }
  } catch {
    // Reported below.
  }
  log('workspace_stuck', { job_id: key, code: 'quarantine_failed' });
}

async function moveAside(root: string, relative: string, key: string): Promise<boolean> {
  const quarantine = join(root, quarantineName);
  await mkdir(quarantine, { recursive: true, mode: 0o700 });
  await chmod(quarantine, 0o700);
  const prefix = `${key}-`;
  let highest = 0;
  for (const name of await readdir(quarantine)) {
    const number = name.startsWith(prefix) ? Number(name.slice(prefix.length)) : Number.NaN;
    if (Number.isSafeInteger(number) && number > highest) {
      highest = number;
    }
  }
  try {
    await rename(join(root, relative), join(quarantine, `${prefix}${highest + 1}`));
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return false;
    }
    throw error;
  }
  return true;
}

function isJobId(name: string): boolean {
  return uuidPattern.test(name) && name === name.toLowerCase();
}

function checkJobId(jobId: string): void {
  if (!isJobId(jobId)) {
    throw new CliError('A job id must be a lower-case UUID', { code: 'invalid_job_id' });
  }
}

async function ensurePrivateDirectory(path: string): Promise<void> {
  await mkdir(path, { recursive: true, mode: 0o700 });
  await chmod(path, 0o700);
}

async function entries(directory: string): Promise<readonly string[]> {
  try {
    return await readdir(directory);
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return [];
    }
    throw error;
  }
}

/** Removes the raw spool; removes or keeps the outbound copy. The spool is never kept. */
async function releaseJob(
  root: string,
  jobId: string,
  options: Parameters<JobDirectories['release']>[0],
  remove: ((path: string) => Promise<void>) | undefined,
  log: Log,
): Promise<void> {
  await disposeDirectory(
    root,
    join(spoolName, jobId),
    `${spoolName}-${jobId}`,
    options.spoolInUse === true ? undefined : remove,
    log,
  );
  if (options.keep) {
    await keepOutbound(root, jobId, options.epoch, remove, log);
  } else {
    await disposeDirectory(
      root,
      join(outboundName, jobId),
      `${outboundName}-${jobId}`,
      remove,
      log,
    );
  }
}

async function keepOutbound(
  root: string,
  jobId: string,
  epoch: number,
  remove: ((path: string) => Promise<void>) | undefined,
  log: Log,
): Promise<void> {
  const source = join(root, outboundName, jobId);
  if (!(await exists(source))) {
    return;
  }
  const unsent = join(root, unsentName);
  try {
    await ensurePrivateDirectory(unsent);
    const target = await unsentNameFor(unsent, jobId, epoch);
    await rename(source, join(unsent, target));
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return;
    }
    await disposeOrKeep(root, jobId, remove, log);
    return;
  }
  await pruneUnsent(root, remove, log);
}

async function disposeOrKeep(
  root: string,
  jobId: string,
  remove: ((path: string) => Promise<void>) | undefined,
  log: Log,
): Promise<void> {
  await disposeDirectory(root, join(outboundName, jobId), `${outboundName}-${jobId}`, remove, log);
}

async function unsentNameFor(unsent: string, jobId: string, epoch: number): Promise<string> {
  const taken = new Set(await entries(unsent));
  let name = `${jobId}-${epoch}`;
  for (let suffix = 1; taken.has(name); suffix += 1) {
    name = `${jobId}-${epoch}-${suffix}`;
  }
  return name;
}

/** Keeps the newest `maxUnsent` kept copies; older ones are removed, or quarantined if not. */
async function pruneUnsent(
  root: string,
  remove: ((path: string) => Promise<void>) | undefined,
  log: Log,
): Promise<void> {
  const unsent = join(root, unsentName);
  const names = await entries(unsent);
  if (names.length <= maxUnsent) {
    return;
  }
  const dated = await Promise.all(
    names.map(async (name) => {
      try {
        const info = await lstat(join(unsent, name));
        return { name, age: info.mtimeMs };
      } catch {
        return { name, age: Number.POSITIVE_INFINITY };
      }
    }),
  );
  dated.sort((left, right) => left.age - right.age || left.name.localeCompare(right.name));
  for (const { name } of dated.slice(0, names.length - maxUnsent)) {
    await disposeDirectory(root, join(unsentName, name), `unsent-${name}`, remove, log);
  }
}

async function exists(path: string): Promise<boolean> {
  try {
    await lstat(path);
    return true;
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return false;
    }
    throw error;
  }
}

/** The CLI's lock protocol, on the root: a live holder refuses the start, a dead one is taken over. */
async function takeLock(root: string): Promise<HeldSpoolLock> {
  try {
    return await acquireSpoolLock(root);
  } catch (error) {
    if (!(error instanceof CliError) || error.code !== 'spool_locked') {
      throw error;
    }
    const holder = 'holderPid' in error ? ` by process ${String(error.holderPid)}` : '';
    throw refused(
      `${root} is already in use${holder}`,
      'stop the other agent or give this one its own workspace root',
      'workspace_root_locked',
    );
  }
}
