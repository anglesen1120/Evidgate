// The agent's host directories for jobs: one per job under one root only the agent can use. Job code
// writes into these, so nothing here follows a link it finds, and what cannot be removed is moved aside
// rather than reused or left where the next job would find it.
import { chmod, lstat, mkdir, readdir, rename } from 'node:fs/promises';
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
import type { Workspace } from './types.js';

const quarantineName = 'quarantine';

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
      let mounted = false;
      return {
        jobId,
        directory,
        abandon: () => {
          mounted = true;
        },
        // A directory a container may still write is moved aside, never walked.
        dispose: () => disposeDirectory(root, jobId, mounted ? undefined : removeDirectory, log),
      };
    },
    async removeLeftovers() {
      const leftovers = (await readdir(root)).filter(
        (name) => uuidPattern.test(name) && name === name.toLowerCase(),
      );
      for (const name of leftovers) {
        await disposeDirectory(root, name, removeDirectory, log);
      }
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
  jobId: string,
  remove: ((path: string) => Promise<void>) | undefined,
  log: Log,
): Promise<void> {
  if (remove !== undefined) {
    try {
      await remove(join(root, jobId));
      return;
    } catch {
      // Not removable: it goes to quarantine below, where nothing uses it again.
    }
  }
  try {
    if (await moveAside(root, jobId)) {
      const code = remove === undefined ? 'still_mounted' : 'remove_failed';
      log('workspace_quarantined', { job_id: jobId, code });
      return;
    }
  } catch {
    // Reported below.
  }
  log('workspace_stuck', { job_id: jobId, code: 'quarantine_failed' });
}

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
