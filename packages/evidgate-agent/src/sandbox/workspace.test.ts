import { chmod, lstat, mkdir, readdir, readFile, stat, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import type { LogFields } from '../log.js';
import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { checkWorkspaceRoot, measureTrees, openWorkspaces, type Workspaces } from './workspace.js';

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

function rootPath(): string {
  return join(scratch.path(), 'root');
}

function workspacePath(): string {
  return join(scratch.path(), 'work');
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
  it('MissingRoot_IsAccepted_AndNothingIsCreated', async () => {
    await expect(checkWorkspaceRoot(rootPath(), uid)).resolves.toBeUndefined();
    expect(await missing(rootPath())).toBe(true);
  });

  it('PrivateDirectory_IsAccepted', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o700 });
    await chmod(root, 0o700);
    await expect(checkWorkspaceRoot(root, uid)).resolves.toBeUndefined();
  });

  it('ReadableByOthers_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o755 });
    await chmod(root, 0o755);
    const error = await refusalOf(checkWorkspaceRoot(root, uid));
    expect(error.code).toBe('workspace_root_refused');
    expect(error.hint).toContain('chmod 700');
  });

  it('WritableByGroup_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o770 });
    await chmod(root, 0o770);
    const error = await refusalOf(checkWorkspaceRoot(root, uid));
    expect(error.code).toBe('workspace_root_refused');
  });

  it('SymlinkedRoot_IsRefused', async () => {
    const real = join(scratch.path(), 'real');
    await mkdir(real, { mode: 0o700 });
    const link = join(scratch.path(), 'link');
    await symlink(real, link);
    const error = await refusalOf(checkWorkspaceRoot(link, uid));
    expect(error.code).toBe('workspace_root_refused');
    expect(error.message).toContain('not a real directory');
  });

  it('RegularFile_IsRefused', async () => {
    const file = await scratch.write('root-file', 'x');
    const error = await refusalOf(checkWorkspaceRoot(file, uid));
    expect(error.code).toBe('workspace_root_refused');
  });

  it('OtherOwnersDirectory_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o700 });
    const error = await refusalOf(checkWorkspaceRoot(root, uid + 1));
    expect(error.code).toBe('workspace_root_refused');
    expect(error.hint).toContain(`chown ${uid + 1}`);
  });
});

describe('openWorkspaces', () => {
  it('MissingRoot_IsCreatedPrivate_WithTheProcessPid', async () => {
    const root = rootPath();
    const workspaces = await opened();
    try {
      const info = await stat(root);
      expect(info.mode & 0o777).toBe(0o700);
      expect((await readFile(join(root, '.lock'), 'utf8')).trim()).toBe(String(process.pid));
    } finally {
      await workspaces.close();
    }
  });

  it('RootReadableByOthers_IsRefused', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o755 });
    await chmod(root, 0o755);
    const error = await refusalOf(opened(root));
    expect(error.code).toBe('workspace_root_refused');
  });

  it('SecondOpen_IsRefused_WhileTheFirstHoldsTheRoot', async () => {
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

  it('StaleLock_IsTakenOver', async () => {
    const root = rootPath();
    await mkdir(root, { mode: 0o700 });
    await writeFile(join(root, '.lock'), '2147483646\n', { mode: 0o600 });
    const workspaces = await opened(root);
    try {
      expect((await readFile(join(root, '.lock'), 'utf8')).trim()).toBe(String(process.pid));
    } finally {
      await workspaces.close();
    }
  });

  it('Close_ReleasesTheLock_SoTheRootOpensAgain', async () => {
    const root = rootPath();
    const first = await opened(root);
    await first.close();
    await first.close();
    expect(await missing(join(root, '.lock'))).toBe(true);
    const second = await opened(root);
    await second.close();
  });
});

describe('Workspaces.create', () => {
  it('NonUuidJobId_IsRefused', async () => {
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
      expect((await readdir(root)).sort()).toEqual(['.lock']);
    } finally {
      await workspaces.close();
    }
  });

  it('NewWorkspace_IsPrivateAndEmpty', async () => {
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

  it('ExistingDirectory_IsMovedAside_AndTheNewOneIsEmpty', async () => {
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

  it('ExistingDirectoryThatCannotBeMovedAside_IsRefusedAsStuck', async () => {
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

  it('ExistingSymlink_IsMovedAside_NotFollowed', async () => {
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
  it('SymlinkInside_PointingOutside_IsRemoved_AndTheTargetStays', async () => {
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

  it('Chmod000Subdirectory_IsRemoved', async () => {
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

  it('UnremovableDirectory_IsQuarantined_AndLoggedWithoutPaths', async () => {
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

  it('UnremovableDirectoryWithBlockedQuarantine_IsLoggedStuck', async () => {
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

  it('DisposeOfMissingWorkspace_Resolves', async () => {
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

describe('Workspaces.removeLeftovers', () => {
  it('RemovesUuidEntries_AndTouchesNothingElse', async () => {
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
      expect(await missing(join(root, '.lock'))).toBe(false);
    } finally {
      await workspaces.close();
    }
  });
});

describe('measureTrees', () => {
  it('Files_CountOnDiskBlocks', async () => {
    const directory = workspacePath();
    await mkdir(directory, { mode: 0o700 });
    const file = join(directory, 'file');
    await writeFile(file, Buffer.alloc(64 * 1024, 1), { mode: 0o600 });
    const expected = (await lstat(directory)).blocks * 512 + (await lstat(file)).blocks * 512;
    expect(await measureTrees([directory])).toBe(expected);
  });

  it('SymlinkTarget_IsNotCounted', async () => {
    const directory = workspacePath();
    await mkdir(directory, { mode: 0o700 });
    const target = await scratch.write('target', Buffer.alloc(256 * 1024, 2));
    const link = join(directory, 'link');
    await symlink(target, link);
    const linkBytes = (await lstat(link)).blocks * 512;
    const dirBytes = (await lstat(directory)).blocks * 512;
    const measured = await measureTrees([directory]);
    expect(measured).toBe(dirBytes + linkBytes);
    expect(measured).toBeLessThan((await lstat(target)).size);
  });

  it('EntryGoneBeforeItIsLookedAt_IsIgnored', async () => {
    const directory = workspacePath();
    await mkdir(directory, { mode: 0o700 });
    expect(await measureTrees([directory, join(directory, 'already-gone')])).toBe(
      (await lstat(directory)).blocks * 512,
    );
  });

  it('UnreadableDirectory_Throws', async () => {
    if (uid === 0) {
      return;
    }
    const directory = workspacePath();
    await mkdir(directory, { mode: 0o700 });
    await chmod(directory, 0o000);
    try {
      await expect(measureTrees([directory])).rejects.toThrow();
    } finally {
      await chmod(directory, 0o700);
    }
  });
});
