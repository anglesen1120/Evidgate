// Reading the job's spool as untrusted input. The job's containers write it, so every path is
// checked before it is opened: only the claim's own producer directory, only regular owned
// files, a bounded total, and no torn line. Anything else is a broken spool, never a partial send.
import { constants as fsConstants } from 'node:fs';
import { lstat, opendir, readdir } from 'node:fs/promises';
import { join } from 'node:path';

import {
  defaultSpoolMaxBytes,
  errnoName,
  openVerifiedFile,
  ProducerSpool,
  runDirBytes,
  type SpoolEvent,
} from '@evidgate/cli/shared';

import type { Stats } from 'node:fs';
import type { FileHandle } from 'node:fs/promises';

const chunkFilePattern = /^(\d{6})\.jsonl$/;
/** The producer directory must be one the reporter wrote: the mode it creates it with. */
const reportedByAgentOnly = 0o700;
/** More names than any reporter writes; counted before anything lists a directory whole. */
export const maxSpoolEntries = 20_000;

export type SpoolVerdict =
  | { readonly kind: 'events'; readonly events: AsyncIterable<SpoolEvent> }
  /** Nothing the job wrote: no directory, or a directory with no complete chunk. */
  | { readonly kind: 'empty' }
  | { readonly kind: 'broken'; readonly reason: string };

/**
 * Opens `<spoolDirectory>/<runId>/<producerId>` for reading. The returned iterable is only
 * trusted after `verdict` says `events`: the pre-flight check has ruled out links, FIFOs,
 * an oversized run directory and a torn final chunk before the first line is parsed.
 */
export async function readJobSpool(o: {
  readonly spoolDirectory: string;
  readonly runId: string;
  readonly producerId: string;
}): Promise<SpoolVerdict> {
  const directory = join(o.spoolDirectory, o.runId, o.producerId);
  const present = await preflight(o.spoolDirectory, o.runId, directory);
  if (present !== undefined) {
    return present;
  }
  try {
    const spool = await ProducerSpool.open({
      spoolDir: o.spoolDirectory,
      runId: o.runId,
      producerId: o.producerId,
      maxBytes: defaultSpoolMaxBytes,
    });
    return { kind: 'events', events: spool.readAll() };
  } catch {
    return { kind: 'broken', reason: 'spool_open_refused' };
  }
}

/** `undefined` when the producer directory is safe to read; a verdict otherwise. */
async function preflight(
  spoolDirectory: string,
  runId: string,
  directory: string,
): Promise<SpoolVerdict | undefined> {
  let stats: Stats;
  try {
    stats = await lstat(directory);
  } catch (error) {
    // The reporter may never have started: that is an empty spool, not a broken one.
    return errnoName(error) === 'ENOENT' ? { kind: 'empty' } : broken('spool_unreadable');
  }
  if (stats.isSymbolicLink() || !stats.isDirectory() || stats.uid !== process.getuid?.()) {
    return broken('spool_unsafe_path');
  }
  if ((stats.mode & 0o777) !== reportedByAgentOnly) {
    return broken('spool_mode_refused');
  }
  const run = await checkRunDirectory(join(spoolDirectory, runId));
  if (run !== undefined) {
    return broken(run);
  }
  const used = await runDirBytes(spoolDirectory, runId).catch(() => Number.NaN);
  if (!Number.isFinite(used)) {
    return broken('spool_unreadable');
  }
  if (used > defaultSpoolMaxBytes) {
    return broken('spool_cap_exceeded');
  }
  return await checkChunks(directory);
}

/** The run directory is the job's to replace too: no link there, and not endlessly many names. */
async function checkRunDirectory(root: string): Promise<string | undefined> {
  try {
    if (!(await lstat(root)).isDirectory()) {
      return 'spool_unsafe_path';
    }
    let seen = 0;
    const pending = [root];
    for (let next = pending.pop(); next !== undefined; next = pending.pop()) {
      for await (const entry of await opendir(next)) {
        seen += 1;
        if (seen > maxSpoolEntries) {
          return 'spool_cap_exceeded';
        }
        if (entry.isDirectory()) {
          pending.push(join(next, entry.name));
        }
      }
    }
    return undefined;
  } catch {
    return 'spool_unreadable';
  }
}

/** Every chunk must be a regular file with a newline-terminated final line. */
async function checkChunks(directory: string): Promise<SpoolVerdict | undefined> {
  let names: string[];
  try {
    names = await readdir(directory);
  } catch {
    return broken('spool_unreadable');
  }
  const chunks = names.filter((name) => chunkFilePattern.test(name)).sort();
  for (const name of chunks) {
    const ok = await chunkEndsWithNewline(join(directory, name));
    if (!ok) {
      return broken(ok === undefined ? 'spool_unsafe_file' : 'spool_torn_tail');
    }
  }
  return undefined;
}

/** `true` when terminated, `false` when torn, `undefined` when the file is not a safe regular file. */
async function chunkEndsWithNewline(path: string): Promise<boolean | undefined> {
  let handle: FileHandle;
  try {
    handle = await openVerifiedFile(path, fsConstants.O_RDONLY);
  } catch {
    return undefined;
  }
  try {
    const { size } = await handle.stat();
    if (size === 0) {
      return true;
    }
    const last = Buffer.allocUnsafe(1);
    const read = await handle.read(last, 0, 1, size - 1);
    return read.bytesRead === 1 && last[0] === 0x0a;
  } catch {
    return undefined;
  } finally {
    await handle.close();
  }
}

function broken(reason: string): SpoolVerdict {
  return { kind: 'broken', reason };
}
