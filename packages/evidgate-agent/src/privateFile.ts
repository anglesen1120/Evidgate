// A file that holds a key or a secret: a regular file, read under a cap, and on POSIX readable by its
// owner only. A problem names the path and the mode, never a byte of the content.
import { readFileBounded } from '@evidgate/cli/shared';

import type { Log } from './log.js';

export type PrivateFile =
  { readonly ok: true; readonly text: string } | { readonly ok: false; readonly problem: string };

let windowsNoticeGiven = false;

export async function readPrivateFile(
  path: string,
  maxBytes: number,
  log: Log,
  platform: NodeJS.Platform = process.platform,
): Promise<PrivateFile> {
  let openMode: number | undefined;
  const read = await readFileBounded(path, maxBytes, {
    verify: (opened) => {
      if (platform !== 'win32' && (opened.mode & 0o077) !== 0) {
        openMode = opened.mode & 0o777;
        return Promise.resolve(false);
      }
      return Promise.resolve(true);
    },
  });
  if (openMode !== undefined) {
    const mode = openMode.toString(8).padStart(4, '0');
    return {
      ok: false,
      problem: `${path} is readable by group or others (mode ${mode}); run chmod 600`,
    };
  }
  if (!read.ok) {
    return { ok: false, problem: `${path} ${describe(read.failure, maxBytes)}` };
  }
  if (platform === 'win32' && !windowsNoticeGiven) {
    windowsNoticeGiven = true;
    log('file_mode_unchecked', { code: 'windows' });
  }
  return { ok: true, text: Buffer.from(read.bytes).toString('utf8') };
}

type Failure = Extract<Awaited<ReturnType<typeof readFileBounded>>, { ok: false }>['failure'];

function describe(failure: Failure, maxBytes: number): string {
  switch (failure.kind) {
    case 'unreadable':
      return `cannot be read (${failure.errno})`;
    case 'not_regular_file':
      return 'is not a regular file';
    case 'empty':
      return 'is empty';
    case 'too_large':
      return `is larger than ${maxBytes} bytes`;
    case 'changed':
      return 'changed while it was read';
  }
}
