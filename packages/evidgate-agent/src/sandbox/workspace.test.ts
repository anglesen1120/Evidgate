import {
  chmod,
  lstat,
  mkdir,
  readdir,
  readFile,
  stat,
  symlink,
  utimes,
  writeFile,
} from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import type { LogFields } from '../log.js';
import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { checkWorkspaceRoot, openWorkspaces, type Workspaces } from './workspace.js';

const jobId = '018f0000-0000-7000-8000-00000000a9e1';
const otherJobId = '018f0000-0000-7000-8000-00000000a9e2';
const uid = typeof process.getuid === 'function' ? process.getuid() : 0;

const scratch = useScratchDirectory();

interface Recorded {
  readonly event: string;
  readonly fields: LogFields | undefined;
}

function recordingLog(events: Recorded[]): (event: string, fields?: LogFields) => void {
  return (event, fields) => {
    events.push({ event, fields });
  };
}

const lockName = 'spool.lock';

async function lockHolder(root: string): Promise<unknown> {
  const record: unknown = JSON.parse(await readFile(join(root, lockName), 'utf8'));
  return typeof record === 'object' && record !== null && 'pid' in record ? record.pid : undefined;
}

function rootPath(): string {
  return join(scratch.path(), 'root');
}

async function refusalOf(action: Promise<unknown>): Promise<CliError> {
  try {
    await action;
  } catch (error) {
    if (error instanceof CliError) {
      return error;
    }
    throw new Error(`expected a CliError, got ${String(error)}`);
  }
  throw new Error('expected a refusal');
}

async function missing(path: string): Promise<boolean> {
  try {
    await lstat(path);
    return false;
  } catch {
    return true;
  }
}

async function opened(root = rootPath()): Promise<Workspaces> {
  return openWorkspaces({ root, uid, log: recordingLog([]) });
}

describe('checkWorkspaceRoot', () => {
  it('checkWorkspaceRoot_MissingRoot_IsAcceptedAndNothingIsCreated', async () => {
    await expect(checkWorkspaceRoot(rootPath(), uid)).resolves.toBeUndefined();
    expect(await missing(rootPath())).toBe(true);
  });

  it('checkWorkspaceRoot_PrivateDirectory_IsAccepted', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o700 });
    await chmod(root, 0o700);
    await expect(checkWorkspaceRoot(root, uid)).resolves.toBeUndefined();
  });

  it('checkWorkspaceRoot_ReadableByOthers_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o755 });
    await chmod(root, 0o755);
    const error = await refusalOf(checkWorkspaceRoot(root, uid));
    expect(error.code).toBe('workspace_root_refused');
    expect(error.hint).toContain('chmod 700');
  });

  it('checkWorkspaceRoot_WritableByGroup_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o770 });
    await chmod(root, 0o770);
    const error = await refusalOf(checkWorkspaceRoot(root, uid));
    expect(error.code).toBe('workspace_root_refused');
  });

  it('checkWorkspaceRoot_SymlinkedRoot_IsRefused', async () => {
    const real = join(scratch.path(), 'real');
    await mkdir(real, { mode: 0o700 });
    const link = join(scratch.path(), 'link');
    await symlink(real, link);
    const error = await refusalOf(checkWorkspaceRoot(link, uid));
    expect(error.code).toBe('workspace_root_refused');
    expect(error.message).toContain('not a real directory');
  });

  it('checkWorkspaceRoot_RegularFile_IsRefused', async () => {
    const file = await scratch.write('root-file', 'x');
    const error = await refusalOf(checkWorkspaceRoot(file, uid));
    expect(error.code).toBe('workspace_root_refused');
  });

  it('checkWorkspaceRoot_OtherOwnersDirectory_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o700 });
    const error = await refusalOf(checkWorkspaceRoot(root, uid + 1));
    expect(error.code).toBe('workspace_root_refused');
    expect(error.hint).toContain(`chown ${uid + 1}`);
  });
});

describe('openWorkspaces', () => {
  it('openWorkspaces_MissingRoot_IsCreatedPrivateWithTheProcessPid', async () => {
    const root = rootPath();
    const workspaces = await opened();
    try {
      const info = await stat(root);
      expect(info.mode & 0o777).toBe(0o700);
      expect(await lockHolder(root)).toBe(process.pid);
    } finally {
      await workspaces.close();
    }
  });

  it('openWorkspaces_RootReadableByOthers_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o755 });
    await chmod(root, 0o755);
    const error = await refusalOf(opened(root));
    expect(error.code).toBe('workspace_root_refused');
  });

  it('openWorkspaces_SecondOpen_IsRefusedWhileTheFirstHoldsTheRoot', async () => {
    const root = rootPath();
    const first = await opened(root);
    try {
      const error = await refusalOf(opened(root));
      expect(error.code).toBe('workspace_root_locked');
      expect(error.message).toContain(String(process.pid));
    } finally {
      await first.close();
    }
  });

  it('openWorkspaces_StaleLock_IsTakenOver', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o700 });
    const stale = JSON.stringify({ pid: 2147483646, started_at: '2020-01-01T00:00:00.000Z' });
    await writeFile(join(root, lockName), stale, { mode: 0o600 });
    const workspaces = await opened(root);
    try {
      expect(await lockHolder(root)).toBe(process.pid);
    } finally {
      await workspaces.close();
    }
  });

  it('openWorkspaces_Close_ReleasesTheLockSoTheRootOpensAgain', async () => {
    const root = rootPath();
    const first = await opened(root);
    await first.close();
    await first.close();
    expect(await missing(join(root, lockName))).toBe(true);
    const second = await opened(root);
    await second.close();
  });
});

describe('Workspaces.create', () => {
  it('create_NonUuidJobId_IsRefused', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      for (const bad of [
        '../escape',
        '../escape-and-more',
        '018F0000-0000-7000-8000-00000000A9E1',
        '',
        'a/b',
      ]) {
        const error = await refusalOf(workspaces.create(bad));
        expect(error.code).toBe('invalid_job_id');
      }
      expect((await readdir(root)).sort()).toEqual([lockName]);
    } finally {
      await workspaces.close();
    }
  });

  it('create_NewWorkspace_IsPrivateAndEmpty', async () => {
    const workspaces = await opened();
    try {
      const workspace = await workspaces.create(jobId);
      expect(workspace.jobId).toBe(jobId);
      expect(workspace.directory).toBe(join(rootPath(), jobId));
      expect((await stat(workspace.directory)).mode & 0o777).toBe(0o700);
      expect(await readdir(workspace.directory)).toEqual([]);
    } finally {
      await workspaces.close();
    }
  });

  it('create_ExistingDirectory_IsMovedAsideAndTheNewOneIsEmpty', async () => {
    const root = rootPath();
    const events: Recorded[] = [];
    const workspaces = await openWorkspaces({ root, uid, log: recordingLog(events) });
    try {
      const old = join(root, jobId);
      await mkdir(old, { mode: 0o700 });
      await writeFile(join(old, 'marker'), 'old', { mode: 0o600 });
      const workspace = await workspaces.create(jobId);
      expect(workspace.directory).toBe(old);
      expect(await readdir(workspace.directory)).toEqual([]);
      expect(await readFile(join(root, 'quarantine', `${jobId}-1`, 'marker'), 'utf8')).toBe('old');
      expect(events).toEqual([
        { event: 'workspace_quarantined', fields: { job_id: jobId, code: 'already_exists' } },
      ]);
    } finally {
      await workspaces.close();
    }
  });

  it('create_ExistingDirectoryThatCannotBeMovedAside_IsRefusedAsStuck', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      await mkdir(join(root, jobId), { mode: 0o700 });
      await writeFile(join(root, 'quarantine'), 'blocking file', { mode: 0o600 });
      const error = await refusalOf(workspaces.create(jobId));
      expect(error.code).toBe('workspace_stuck');
      expect(await readdir(join(root, jobId))).toEqual([]);
    } finally {
      await workspaces.close();
    }
  });

  it('create_ExistingSymlink_IsMovedAsideNotFollowed', async () => {
    const root = rootPath();
    const outside = join(scratch.path(), 'outside');
    await mkdir(outside, { mode: 0o700 });
    await writeFile(join(outside, 'keep'), 'keep', { mode: 0o600 });
    const workspaces = await opened(root);
    try {
      await symlink(outside, join(root, jobId));
      const workspace = await workspaces.create(jobId);
      expect(await readdir(workspace.directory)).toEqual([]);
      expect(await readFile(join(outside, 'keep'), 'utf8')).toBe('keep');
      expect((await lstat(join(root, 'quarantine', `${jobId}-1`))).isSymbolicLink()).toBe(true);
    } finally {
      await workspaces.close();
    }
  });
});

describe('Workspace.dispose', () => {
  it('dispose_SymlinkInside_PointingOutsideIsRemovedAndTheTargetStays', async () => {
    const outside = join(scratch.path(), 'outside');
    await mkdir(outside, { mode: 0o700 });
    await writeFile(join(outside, 'keep'), 'keep', { mode: 0o600 });
    const workspaces = await opened();
    try {
      const workspace = await workspaces.create(jobId);
      await writeFile(join(workspace.directory, 'own'), 'own');
      await symlink(outside, join(workspace.directory, 'dir-link'));
      await symlink(join(outside, 'keep'), join(workspace.directory, 'file-link'));
      await workspace.dispose();
      expect(await missing(workspace.directory)).toBe(true);
      expect(await readFile(join(outside, 'keep'), 'utf8')).toBe('keep');
      expect(await readdir(outside)).toEqual(['keep']);
    } finally {
      await workspaces.close();
    }
  });

  it('dispose_Chmod000Subdirectory_IsRemoved', async () => {
    const workspaces = await opened();
    try {
      const workspace = await workspaces.create(jobId);
      const locked = join(workspace.directory, 'locked');
      const deeper = join(locked, 'deeper');
      await mkdir(deeper, { recursive: true, mode: 0o700 });
      await writeFile(join(deeper, 'file'), 'x', { mode: 0o600 });
      await chmod(deeper, 0o000);
      await chmod(locked, 0o000);
      await workspace.dispose();
      expect(await missing(workspace.directory)).toBe(true);
    } finally {
      await workspaces.close();
    }
  });

  it('dispose_UnremovableDirectory_IsQuarantinedAndLoggedWithoutPaths', async () => {
    const root = rootPath();
    const events: Recorded[] = [];
    const workspaces = await openWorkspaces({
      root,
      uid,
      log: recordingLog(events),
      removeDirectory: () => Promise.reject(new Error('injected removal failure')),
    });
    try {
      const workspace = await workspaces.create(jobId);
      await writeFile(join(workspace.directory, 'file'), 'content', { mode: 0o600 });
      await expect(workspace.dispose()).resolves.toBeUndefined();
      expect(await missing(workspace.directory)).toBe(true);
      expect(await readFile(join(root, 'quarantine', `${jobId}-1`, 'file'), 'utf8')).toBe(
        'content',
      );
      expect(events).toEqual([
        { event: 'workspace_quarantined', fields: { job_id: jobId, code: 'remove_failed' } },
      ]);
      expect(JSON.stringify(events)).not.toContain(root);
    } finally {
      await workspaces.close();
    }
  });

  it('dispose_UnremovableDirectoryWithBlockedQuarantine_IsLoggedStuck', async () => {
    const root = rootPath();
    const events: Recorded[] = [];
    const workspaces = await openWorkspaces({
      root,
      uid,
      log: recordingLog(events),
      removeDirectory: () => Promise.reject(new Error('injected removal failure')),
    });
    try {
      const workspace = await workspaces.create(jobId);
      await writeFile(join(root, 'quarantine'), 'blocking file', { mode: 0o600 });
      await expect(workspace.dispose()).resolves.toBeUndefined();
      expect(await missing(workspace.directory)).toBe(false);
      expect(events).toEqual([
        { event: 'workspace_stuck', fields: { job_id: jobId, code: 'quarantine_failed' } },
      ]);
      expect(JSON.stringify(events)).not.toContain(root);
    } finally {
      await workspaces.close();
    }
  });

  it('dispose_DisposeOfMissingWorkspace_Resolves', async () => {
    const workspaces = await opened();
    try {
      const workspace = await workspaces.create(jobId);
      await workspace.dispose();
      await expect(workspace.dispose()).resolves.toBeUndefined();
    } finally {
      await workspaces.close();
    }
  });
});

describe('Workspace.abandon', () => {
  it('Workspace_AbandonedThenDisposed_IsMovedAsideWithoutBeingWalked', async () => {
    const root = rootPath();
    const events: Recorded[] = [];
    const removed: string[] = [];
    const workspaces = await openWorkspaces({
      root,
      uid,
      log: recordingLog(events),
      removeDirectory: (path: string) => {
        removed.push(path);
        return Promise.resolve();
      },
    });
    try {
      const workspace = await workspaces.create(jobId);
      workspace.abandon();
      await workspace.dispose();

      expect(removed).toEqual([]);
      expect(await missing(join(root, jobId))).toBe(true);
      expect(await missing(join(root, 'quarantine', `${jobId}-1`))).toBe(false);
      expect(events).toContainEqual({
        event: 'workspace_quarantined',
        fields: { job_id: jobId, code: 'still_mounted' },
      });
    } finally {
      await workspaces.close();
    }
  });
});

describe('Workspaces.openJob and JobDirectories.release', () => {
  function jobIdFor(index: number): string {
    return `018f0000-0000-7000-8000-${String(index).padStart(12, '0')}`;
  }

  it('openJob_JobDirectories_ArePrivateAndEmpty', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      const directories = await workspaces.openJob(jobId);
      expect(directories.spoolDirectory).toBe(join(root, 'spool', jobId));
      expect(directories.outboundDirectory).toBe(join(root, 'outbound', jobId));
      expect((await stat(directories.spoolDirectory)).mode & 0o777).toBe(0o700);
      expect((await stat(directories.outboundDirectory)).mode & 0o777).toBe(0o700);
      expect(await readdir(directories.spoolDirectory)).toEqual([]);
      expect(await readdir(directories.outboundDirectory)).toEqual([]);
    } finally {
      await workspaces.close();
    }
  });

  it('release_KeepMovesOutboundToUnsentAndAlwaysRemovesTheSpool', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      const directories = await workspaces.openJob(jobId);
      await writeFile(join(directories.spoolDirectory, 'raw.jsonl'), 'raw');
      await writeFile(join(directories.outboundDirectory, 'events.jsonl'), 'redacted');
      await directories.release({ keep: true, epoch: 3 });
      expect(await missing(directories.spoolDirectory)).toBe(true);
      expect(await missing(directories.outboundDirectory)).toBe(true);
      const kept = join(root, 'unsent', `${jobId}-3`);
      expect(await readFile(join(kept, 'events.jsonl'), 'utf8')).toBe('redacted');
      expect(await missing(join(kept, 'raw.jsonl'))).toBe(true);
    } finally {
      await workspaces.close();
    }
  });

  it('release_NotKept_RemovesTheOutboundCopyWithoutLeavingUnsent', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      const directories = await workspaces.openJob(jobId);
      await writeFile(join(directories.outboundDirectory, 'events.jsonl'), 'redacted');
      await directories.release({ keep: false, epoch: 4 });
      expect(await missing(directories.spoolDirectory)).toBe(true);
      expect(await missing(directories.outboundDirectory)).toBe(true);
      expect(await missing(join(root, 'unsent'))).toBe(true);
    } finally {
      await workspaces.close();
    }
  });

  it('release_TwentyOneKeptCopies_RemovesOnlyTheOldest', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      for (let index = 0; index < 21; index += 1) {
        const id = jobIdFor(index);
        const directories = await workspaces.openJob(id);
        const at = new Date(1_900_000_000_000 + index * 60_000);
        await utimes(directories.outboundDirectory, at, at);
        await writeFile(
          join(directories.outboundDirectory, 'events.jsonl'),
          `job-${String(index)}`,
        );
        await directories.release({ keep: true, epoch: 1 });
      }
      const unsent = join(root, 'unsent');
      const kept = await readdir(unsent);
      expect(kept).toHaveLength(20);
      expect(await missing(join(unsent, `${jobIdFor(0)}-1`))).toBe(true);
      expect(await readFile(join(unsent, `${jobIdFor(20)}-1`, 'events.jsonl'), 'utf8')).toBe(
        'job-20',
      );
    } finally {
      await workspaces.close();
    }
  });
});

describe('Workspaces.removeLeftovers job directories', () => {
  it('removeLeftovers_SpoolsAndOutbound_RemovesSpoolsAndKeepsOutboundUnderUnsent', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      const spool = join(root, 'spool', jobId);
      const outbound = join(root, 'outbound', jobId);
      await mkdir(spool, { recursive: true, mode: 0o700 });
      await mkdir(outbound, { recursive: true, mode: 0o700 });
      await writeFile(join(spool, 'raw.jsonl'), 'raw');
      await writeFile(join(outbound, 'events.jsonl'), 'redacted');

      await workspaces.removeLeftovers();

      expect(await missing(spool)).toBe(true);
      expect(await missing(outbound)).toBe(true);
      expect(await readFile(join(root, 'unsent', `${jobId}-0`, 'events.jsonl'), 'utf8')).toBe(
        'redacted',
      );
    } finally {
      await workspaces.close();
    }
  });
});
describe('Workspaces.removeLeftovers', () => {
  it('removeLeftovers_UuidEntries_AreRemovedAndNothingElseIsTouched', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      const old = await workspaces.create(jobId);
      await mkdir(join(old.directory, 'nested'), { mode: 0o700 });
      await writeFile(join(old.directory, 'nested', 'file'), 'x');
      const second = await workspaces.create(otherJobId);
      await second.dispose();
      await mkdir(join(root, otherJobId), { mode: 0o700 });
      await writeFile(join(root, otherJobId, 'file'), 'x');
      const fileId = '018f0000-0000-7000-8000-00000000b0b0';
      await writeFile(join(root, fileId), 'x');
      const upperId = '018F0000-0000-7000-8000-00000000C0C0';
      await mkdir(join(root, upperId), { mode: 0o700 });
      await mkdir(join(root, 'quarantine'), { mode: 0o700 });
      await mkdir(join(root, 'quarantine', `${jobId}-3`), { mode: 0o700 });
      await writeFile(join(root, 'notes.txt'), 'keep');
      await mkdir(join(root, 'not-a-uuid'), { mode: 0o700 });

      await workspaces.removeLeftovers();

      expect(await missing(join(root, jobId))).toBe(true);
      expect(await missing(join(root, otherJobId))).toBe(true);
      expect(await missing(join(root, fileId))).toBe(true);
      expect(await missing(join(root, upperId))).toBe(false);
      expect(await missing(join(root, 'quarantine', `${jobId}-3`))).toBe(false);
      expect(await readFile(join(root, 'notes.txt'), 'utf8')).toBe('keep');
      expect(await missing(join(root, 'not-a-uuid'))).toBe(false);
      expect(await missing(join(root, lockName))).toBe(false);
    } finally {
      await workspaces.close();
    }
  });
});
