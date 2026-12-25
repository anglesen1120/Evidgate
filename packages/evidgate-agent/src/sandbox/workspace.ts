// The agent's host directories for jobs: one per job under one root only the agent can use. Job code
// writes into these, so nothing here follows a link it finds, and what cannot be removed is moved aside
// rather than reused or left where the next job would find it.
import {
  chmod,
  link,
  lstat,
  mkdir,
  open,
  readdir,
  readFile,
  rename,
  rmdir,
  unlink,
} from 'node:fs/promises';
import { join } from 'node:path';

import { CliError, errnoName } from '@evidgate/cli/shared';

import { uuidPattern } from '../claim.js';
import type { Log } from '../log.js';
import type { Workspace } from './types.js';

const lockName = '.lock';
const quarantineName = 'quarantine';
// A tree of tens of thousands of files is removed or measured a few entries at a time, not one by one
// and not all at once.
const concurrency = 32;
// `blocks` is always counted in units of 512 bytes, whatever the file system's own block size is.
const blockBytes = 512;

export interface Workspaces {
  /** A fresh, empty directory for the job. A directory already there is moved aside, never reused. */
  create(jobId: string): Promise<Workspace>;
  /** Removes what an earlier run left under a job id. Touches no other name in the root. */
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
  await takeLock(root);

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
          moved = await moveAside(root, jobId);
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
      return {
        jobId,
        directory,
        dispose: () => disposeDirectory(root, jobId, removeDirectory, log),
      };
    },
    async removeLeftovers() {
      const leftovers = (await readdir(root)).filter(
        (name) => uuidPattern.test(name) && name === name.toLowerCase(),
      );
      await forEachBounded(leftovers, (name) => disposeDirectory(root, name, removeDirectory, log));
    },
    async close() {
      if (closed) {
        return;
      }
      closed = true;
      await releaseLock(root);
    },
  };
}

async function disposeDirectory(
  root: string,
  jobId: string,
  removeDirectory: (path: string) => Promise<void>,
  log: Log,
): Promise<void> {
  try {
    await removeDirectory(join(root, jobId));
    return;
  } catch {
    // Not removable: it goes to quarantine below, where nothing uses it again.
  }
  try {
    if (await moveAside(root, jobId)) {
      log('workspace_quarantined', { job_id: jobId, code: 'remove_failed' });
      return;
    }
  } catch {
    // Reported below.
  }
  log('workspace_stuck', { job_id: jobId, code: 'quarantine_failed' });
}

/** Renames `<root>/<jobId>` to the next free `quarantine/<jobId>-<n>`. False when nothing was there. */
async function moveAside(root: string, jobId: string): Promise<boolean> {
  const quarantine = join(root, quarantineName);
  await mkdir(quarantine, { recursive: true, mode: 0o700 });
  await chmod(quarantine, 0o700);
  const prefix = `${jobId}-`;
  let highest = 0;
  for (const name of await readdir(quarantine)) {
    const number = name.startsWith(prefix) ? Number(name.slice(prefix.length)) : Number.NaN;
    if (Number.isSafeInteger(number) && number > highest) {
      highest = number;
    }
  }
  try {
    await rename(join(root, jobId), join(quarantine, `${prefix}${highest + 1}`));
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return false;
    }
    throw error;
  }
  return true;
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

/**
 * Deletes a tree without following a link: a link is removed as itself. Job code may have taken the
 * permissions off its own directories, so each real directory is opened up before it is read. No job
 * is running when this is called, so the directory cannot be swapped for a link between the two calls.
 */
export async function removeTree(path: string): Promise<void> {
  let info;
  try {
    info = await lstat(path);
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return;
    }
    throw error;
  }
  if (!info.isDirectory()) {
    await ignoreMissing(() => unlink(path));
    return;
  }
  await chmod(path, 0o700);
  const names = await readdir(path);
  await forEachBounded(names, (name) => removeTree(join(path, name)));
  await ignoreMissing(() => rmdir(path));
}

async function ignoreMissing(action: () => Promise<void>): Promise<void> {
  try {
    await action();
  } catch (error) {
    if (errnoName(error) !== 'ENOENT') {
      throw error;
    }
  }
}

async function forEachBounded<T>(
  items: readonly T[],
  action: (item: T) => Promise<void>,
): Promise<void> {
  for (let start = 0; start < items.length; start += concurrency) {
    await Promise.all(items.slice(start, start + concurrency).map(action));
  }
}

/**
 * Bytes on disk of the trees: what each entry occupies, a link counted as itself and never followed.
 * Job code writes while this runs, so an entry that is gone by the time it is looked at is skipped. A
 * directory that cannot be read makes it throw; the caller treats that as over the limit.
 */
export async function measureTrees(directories: readonly string[]): Promise<number> {
  let total = 0;
  const pending = [...directories];
  while (pending.length > 0) {
    const batch = pending.splice(-concurrency);
    const results = await Promise.all(batch.map(measureEntry));
    for (const result of results) {
      total += result.bytes;
      for (const child of result.children) {
        pending.push(child);
      }
    }
  }
  return total;
}

async function measureEntry(path: string): Promise<{ bytes: number; children: string[] }> {
  const gone = { bytes: 0, children: [] };
  let info;
  try {
    info = await lstat(path);
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return gone;
    }
    throw error;
  }
  const bytes = info.blocks * blockBytes;
  if (!info.isDirectory()) {
    return { bytes, children: [] };
  }
  try {
    return { bytes, children: (await readdir(path)).map((name) => join(path, name)) };
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return gone;
    }
    throw error;
  }
}

/**
 * The lock file is written under a private name and linked into place, so another agent never sees it
 * empty. A lock whose process is gone is taken over once; a live one refuses the start.
 */
async function takeLock(root: string): Promise<void> {
  const lockPath = join(root, lockName);
  for (let attempt = 0; attempt < 2; attempt += 1) {
    if (await claimLock(root, lockPath)) {
      return;
    }
    const holder = await liveHolder(lockPath);
    if (holder !== undefined) {
      throw refused(
        `${root} is already in use by process ${holder}`,
        'stop the other agent or give this one its own workspace root',
        'workspace_root_locked',
      );
    }
    await ignoreMissing(() => unlink(lockPath));
  }
  throw refused(
    `${root} was taken by another agent while it started`,
    'start the agents one at a time',
    'workspace_root_locked',
  );
}

async function claimLock(root: string, lockPath: string): Promise<boolean> {
  const draft = join(root, `${lockName}.${process.pid}`);
  await ignoreMissing(() => unlink(draft));
  const handle = await open(draft, 'wx', 0o600);
  try {
    await handle.writeFile(`${process.pid}\n`);
  } finally {
    await handle.close();
  }
  try {
    await link(draft, lockPath);
    return true;
  } catch (error) {
    if (errnoName(error) === 'EEXIST') {
      return false;
    }
    throw error;
  } finally {
    await ignoreMissing(() => unlink(draft));
  }
}

/** The pid in the lock when that process still runs; a missing, unreadable or odd file counts as gone. */
async function liveHolder(lockPath: string): Promise<number | undefined> {
  let text;
  try {
    text = await readFile(lockPath, 'utf8');
  } catch {
    return undefined;
  }
  if (!/^\d{1,10}\s*$/.test(text)) {
    return undefined;
  }
  const pid = Number(text);
  if (pid <= 0) {
    return undefined;
  }
  try {
    process.kill(pid, 0);
    return pid;
  } catch (error) {
    // The process exists but is another user's.
    return errnoName(error) === 'EPERM' ? pid : undefined;
  }
}

async function releaseLock(root: string): Promise<void> {
  const lockPath = join(root, lockName);
  let text;
  try {
    text = await readFile(lockPath, 'utf8');
  } catch (error) {
    if (errnoName(error) === 'ENOENT') {
      return;
    }
    throw error;
  }
  // Only a lock this process wrote; another agent may have taken it over since.
  if (text.trim() === String(process.pid)) {
    await ignoreMissing(() => unlink(lockPath));
  }
}
