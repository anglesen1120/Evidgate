// One atomic owner-only file replace for CLI output that must never be seen half-written:
// a 0600 temp file in the target's directory, fsynced, renamed over the target (which
// replaces a symlink at the target instead of following it), then the directory fsynced.
import { randomUUID } from 'node:crypto';
import { constants as fsConstants } from 'node:fs';
import { rename, unlink } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';

import { fsyncDirectorySync, openVerifiedFile, writeAll } from './spoolFs.js';
import { spoolFileMode } from './spoolLimits.js';

import type { FileHandle } from 'node:fs/promises';

/**
 * Replaces `path` with `text` atomically. The directory must exist. Every failure rethrows the
 * underlying error after the temp file is removed; the caller maps it to its own fixed message.
 */
export async function writePrivateFileAtomic(path: string, text: string): Promise<void> {
  const target = resolve(path);
  const temp = `${target}.${randomUUID()}.tmp`;
  let handle: FileHandle | undefined;
  try {
    handle = await openVerifiedFile(
      temp,
      fsConstants.O_WRONLY | fsConstants.O_CREAT | fsConstants.O_EXCL,
      spoolFileMode,
    );
    await writeAll(handle, Buffer.from(text, 'utf8'));
    await handle.sync();
    await handle.close();
    handle = undefined;
    await rename(temp, target);
    fsyncDirectorySync(dirname(target));
  } catch (error) {
    if (handle !== undefined) await handle.close().catch(() => undefined);
    await unlink(temp).catch(() => undefined);
    throw error;
  }
}
