// Measures and removes the trees job code writes into, with the host's own tools: they never follow a
// link they meet, take any file name and depth, and hold no list of a tree's entries in the agent.
import { spawn } from 'node:child_process';
import { lstat, unlink } from 'node:fs/promises';
import { createInterface } from 'node:readline';

import { errnoName } from '@evidgate/cli/shared';

// A tree that takes longer than this to read or delete counts as one that cannot be.
const measureTimeoutMs = 60_000;
const removeTimeoutMs = 300_000;
const maxTotalBytes = 64 * 1024;
// What `du` says of an entry that was removed or replaced while it read the tree.
const vanished = /(?:No such file or directory|Not a directory|Too many levels of symbolic links)$/;

interface ToolResult {
  /** `null` when the tool could not start or was ended before it finished. */
  readonly code: number | null;
  readonly stdout: string;
}

interface ToolOptions {
  readonly signal?: AbortSignal | undefined;
  /** Every line of stderr, read as it comes so that no amount of them ends the tool. */
  readonly onError?: (line: string) => void;
}

function tool(
  name: 'du' | 'chmod' | 'rm',
  args: readonly string[],
  timeoutMs: number,
  { signal, onError }: ToolOptions = {},
): Promise<ToolResult> {
  const child = spawn(name, [...args], {
    // The C locale keeps the messages that are read below as they are.
    env: { PATH: process.env['PATH'], LC_ALL: 'C' },
    // Its own process group: a terminal's Ctrl-C reaches the agent only.
    detached: true,
    timeout: timeoutMs,
    killSignal: 'SIGKILL',
    stdio: ['ignore', 'pipe', onError === undefined ? 'ignore' : 'pipe'],
    ...(signal === undefined ? {} : { signal }),
  });
  let stdout = '';
  child.stdout?.on('data', (chunk: Buffer) => {
    stdout += chunk.toString('utf8', 0, Math.max(0, maxTotalBytes - stdout.length));
  });
  // A spawn that failed for lack of descriptors has no streams at all.
  if (child.stderr && onError !== undefined) {
    createInterface({ input: child.stderr }).on('line', onError);
  }
  return new Promise((resolve) => {
    child.once('error', () => {
      resolve({ code: null, stdout });
    });
    child.once('close', (code) => {
      resolve({ code, stdout });
    });
  });
}

/**
 * Bytes on disk of the trees: what each entry occupies, a link counted as itself. An entry that
 * vanishes while a tree is read is skipped; anything else that keeps a total from being complete is
 * an error.
 */
export async function measureTrees(
  paths: readonly string[],
  signal?: AbortSignal,
): Promise<number> {
  let bytes = 0;
  // One run a tree, so that each has to answer with a total of its own.
  for (const path of paths) {
    bytes += await measureTree(path, signal);
  }
  return bytes;
}

async function measureTree(path: string, signal: AbortSignal | undefined): Promise<number> {
  let unexpected = false;
  const result = await tool('du', ['-sk', '--', path], measureTimeoutMs, {
    signal,
    onError: (line) => {
      unexpected ||= !vanished.test(line);
    },
  });
  // Status 1 is `du`'s word for something it could not read; a tool that was ended has none.
  const complete = result.code === 0 || (result.code === 1 && !unexpected);
  const size = /^(\d+)\t/.exec(result.stdout)?.[1];
  if (complete && size !== undefined) {
    return Number(size) * 1024;
  }
  if (complete && (await isGone(path))) {
    return 0;
  }
  throw new Error('the workspace cannot be measured');
}

async function isGone(path: string): Promise<boolean> {
  try {
    await lstat(path);
    return false;
  } catch (error) {
    return errnoName(error) === 'ENOENT';
  }
}

/**
 * Deletes a tree without following a link: a link is removed as itself. Job code may have taken the
 * permissions off its own directories, so they are given back first. The caller makes sure no job
 * is running.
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
    await unlink(path);
    return;
  }
  // A failure here shows as a failure of the removal.
  await tool('chmod', ['-R', 'u+rwX', '--', path], removeTimeoutMs);
  if ((await tool('rm', ['-rf', '--', path], removeTimeoutMs)).code !== 0) {
    throw new Error('the tree cannot be removed');
  }
}
