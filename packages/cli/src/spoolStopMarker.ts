// The `stopped-by` marker: `runs exec` writes it when the shard's time limit fires, and
// `runs finalize` reads it to send `stopped_by`. It is replaced atomically (tmp 0600 +
// fsync + rename + directory fsync), never cleared by a later `exec`, and removed only when
// the producer directory is purged after finalize.
import { constants as fsConstants } from 'node:fs';
import { rename, unlink } from 'node:fs/promises';
import { join } from 'node:path';

import { SpoolCorruptError, unsafePath } from './spoolErrors.js';
import {
  fsyncDirectorySync,
  hardenDirectory,
  mkdirOwned,
  openVerifiedFile,
  readVerifiedText,
  writeAll,
} from './spoolFs.js';
import { assertValidSpoolId, assertWithinSpoolDir } from './spoolIds.js';
import {
  O_NOFOLLOW,
  spoolFileMode,
  stoppedByFileName,
  stoppedByTmpFileName,
} from './spoolLimits.js';

/** The one closed value openapi `finalizeRun.stopped_by` accepts. */
export type StoppedByValue = 'shard_timeout';

export interface StoppedByLocation {
  readonly spoolDir: string;
  readonly runId: string;
  readonly producerId: string;
}

function producerDirectory(location: StoppedByLocation): string {
  const { spoolDir, runId, producerId } = location;
  assertValidSpoolId('run_id', runId);
  assertValidSpoolId('producer_id', producerId);
  const runDirectory = join(spoolDir, runId);
  const directory = join(runDirectory, producerId);
  assertWithinSpoolDir(spoolDir, runDirectory, 'run_id', runId);
  assertWithinSpoolDir(spoolDir, directory, 'producer_id', producerId);
  return directory;
}

/** Atomically writes `shard_timeout` into the producer's directory, creating it if missing. */
export async function writeStoppedBy(
  location: StoppedByLocation,
  value: StoppedByValue = 'shard_timeout',
): Promise<void> {
  const directory = producerDirectory(location);
  const runDirectory = join(location.spoolDir, location.runId);
  await mkdirOwned(runDirectory);
  await hardenDirectory(runDirectory);
  await mkdirOwned(directory);
  await hardenDirectory(directory);
  const tmpPath = join(directory, stoppedByTmpFileName);
  const targetPath = join(directory, stoppedByFileName);
  // A leftover tmp is a crash between write and rename; a planted symlink is never followed.
  await unlink(tmpPath).catch((error: unknown) => {
    if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
  });
  const handle = await openVerifiedFile(
    tmpPath,
    fsConstants.O_WRONLY | fsConstants.O_CREAT | fsConstants.O_EXCL | O_NOFOLLOW,
    spoolFileMode,
  );
  try {
    await writeAll(handle, Buffer.from(`${value}\n`, 'utf8'));
    await handle.sync();
  } finally {
    await handle.close();
  }
  await rename(tmpPath, targetPath);
  fsyncDirectorySync(directory);
}

/** The marker in one producer directory, or `undefined` when there is none. */
export async function readStoppedBy(directory: string): Promise<StoppedByValue | undefined> {
  let text: string;
  try {
    text = await readVerifiedText(join(directory, stoppedByFileName));
  } catch (error) {
    const code = (error as NodeJS.ErrnoException).code;
    if (code === 'ENOENT') return undefined;
    if (code === 'ELOOP' || code === 'EISDIR' || code === 'ENOTDIR') {
      throw unsafePath('the stopped-by marker is not a regular file');
    }
    throw error;
  }
  const value = text.trim();
  if (value === 'shard_timeout') return value;
  throw new SpoolCorruptError({
    chunk: stoppedByFileName,
    lineNumber: 1,
    reason: 'value is not shard_timeout',
  });
}
