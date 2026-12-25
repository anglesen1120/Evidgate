// A job's own host directories: the raw spool and the outbound copy, what releasing them keeps and
// removes, and what a restart makes of what a crash left.
import { lstat, mkdir, readdir, readFile, rm, stat, utimes, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { openWorkspaces, type Workspaces } from './workspace.js';

const jobId = '018f0000-0000-7000-8000-00000000a9e1';
const uid = typeof process.getuid === 'function' ? process.getuid() : 0;
const scratch = useScratchDirectory();

function rootPath(): string {
  return join(scratch.path(), 'root');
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
  return openWorkspaces({ root, uid, log: () => undefined });
}

describe('Workspaces.openJob', () => {
  it('openJob_OutboundCannotBeMade_LeavesNoSpoolSoTheJobOpensAgain', async () => {
    const root = rootPath();
    const workspaces = await opened(root);
    try {
      const blocked = join(root, 'outbound', jobId);
      await mkdir(blocked, { recursive: true });
      await expect(workspaces.openJob(jobId)).rejects.toBeInstanceOf(CliError);
      expect(await missing(join(root, 'spool', jobId))).toBe(true);
      await rm(blocked, { recursive: true });
      await expect(workspaces.openJob(jobId)).resolves.toMatchObject({ jobId });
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
