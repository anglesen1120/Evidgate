// The `stopped-by` marker: atomic 0600 write, strict read, and no path/content echo.
import { chmod, mkdtemp, readFile, readdir, rm, stat, symlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { CliError } from './errors.js';
import { readStoppedBy, writeStoppedBy } from './spoolStopMarker.js';

const runId = '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8';
const producerId = 'shard-1';

async function refusalOf(run: () => Promise<unknown>): Promise<CliError> {
  try {
    await run();
  } catch (error) {
    if (error instanceof CliError) return error;
    throw error;
  }
  throw new Error('expected a CliError');
}

describe('spool stopped-by marker', () => {
  async function tempDir(): Promise<string> {
    return await mkdtemp(join(tmpdir(), 'evidgate-marker-'));
  }

  it('SpoolStopMarker_WritesAtomicallyWith0600_AndReadsBack', async () => {
    const spoolDir = await tempDir();
    try {
      const location = { spoolDir, runId, producerId };
      await writeStoppedBy(location);

      const directory = join(spoolDir, runId, producerId);
      const path = join(directory, 'stopped-by');
      expect(await readFile(path, 'utf8')).toBe('shard_timeout\n');
      expect(await readStoppedBy(directory)).toBe('shard_timeout');
      if (process.platform !== 'win32') {
        expect((await stat(path)).mode & 0o777).toBe(0o600);
      }
      expect((await readdir(directory)).filter((name) => name.endsWith('.tmp'))).toEqual([]);

      // A leftover tmp (crash before rename) is replaced, not followed, and a rewrite is fine.
      await writeFile(join(directory, 'stopped-by.tmp'), 'junk');
      await writeStoppedBy(location);
      expect(await readStoppedBy(directory)).toBe('shard_timeout');
      expect((await readdir(directory)).filter((name) => name.endsWith('.tmp'))).toEqual([]);
    } finally {
      await rm(spoolDir, { recursive: true, force: true });
    }
  });

  it('SpoolStopMarker_CorruptOrSymlinkMarker_IsRefusedWithoutEchoing', async () => {
    const spoolDir = await tempDir();
    try {
      const location = { spoolDir, runId, producerId };
      await writeStoppedBy(location);
      const directory = join(spoolDir, runId, producerId);
      const path = join(directory, 'stopped-by');

      await chmod(path, 0o600);
      await writeFile(path, 'canceled\n');
      const corrupt = await refusalOf(() => readStoppedBy(directory));
      expect(corrupt.code).toBe('spool_corrupt');
      expect(corrupt.message).not.toContain('canceled');

      await rm(path);
      const target = join(directory, 'elsewhere');
      await writeFile(target, 'shard_timeout\n');
      await symlink(target, path);
      const link = await refusalOf(() => readStoppedBy(directory));
      expect(link.code).toBe('spool_unsafe_path');
    } finally {
      await rm(spoolDir, { recursive: true, force: true });
    }
  });

  it('SpoolStopMarker_MissingMarkerIsUndefined_AndBadIdsRefused', async () => {
    const spoolDir = await tempDir();
    try {
      const directory = join(spoolDir, runId, producerId);
      await writeStoppedBy({ spoolDir, runId, producerId });
      await rm(join(directory, 'stopped-by'));
      expect(await readStoppedBy(directory)).toBeUndefined();

      const bad = await refusalOf(() =>
        writeStoppedBy({ spoolDir, runId, producerId: '../escape' }),
      );
      expect(bad.code).toBe('invalid_spool_id');
    } finally {
      await rm(spoolDir, { recursive: true, force: true });
    }
  });
});
