// Measures and removes the trees job code writes into, with the host's own tools: they never follow a
// link they meet, take any file name and depth, and hold no list of a tree's entries in the agent.
import { execFile } from 'node:child_process';
import { lstat, unlink } from 'node:fs/promises';

import { errnoName } from '@evidgate/cli/shared';

// A tree that takes longer than this to read or delete counts as one that cannot be.
const measureTimeoutMs = 60_000;
const removeTimeoutMs = 300_000;
const maxToolOutputBytes = 64 * 1024;

interface ToolResult {
  readonly failed: boolean;
  readonly stdout: string;
  readonly stderr: string;
}

function tool(
  name: 'du' | 'chmod' | 'rm',
  args: readonly string[],
  timeoutMs: number,
  signal?: AbortSignal,
): Promise<ToolResult> {
  return new Promise((resolve) => {
    execFile(
      name,
      [...args],
      {
        // The C locale keeps the messages that are read below as they are.
        env: { PATH: process.env['PATH'], LC_ALL: 'C' },
        timeout: timeoutMs,
        maxBuffer: maxToolOutputBytes,
        killSignal: 'SIGKILL',
        ...(signal === undefined ? {} : { signal }),
      },
      (error, stdout, stderr) => {
        resolve({ failed: error !== null, stdout, stderr });
      },
    );
  });
}

/**
 * Bytes on disk of the trees: what each entry occupies, a link counted as itself. An entry that
 * vanishes while the tree is read is skipped; anything that cannot be read is an error.
 */
export async function measureTrees(
  paths: readonly string[],
  signal?: AbortSignal,
): Promise<number> {
  const result = await tool('du', ['-sk', '--', ...paths], measureTimeoutMs, signal);
  const gone = result.stderr
    .split('\n')
    .every((line) => line === '' || line.endsWith('No such file or directory'));
  // A tool that was ended or could not start says nothing; only vanished entries excuse a failure.
  if (result.failed && (!gone || result.stderr === '')) {
    throw new Error('the workspace cannot be measured');
  }
  let kilobytes = 0;
  for (const line of result.stdout.split('\n')) {
    const size = /^(\d+)\t/.exec(line)?.[1];
    kilobytes += size === undefined ? 0 : Number(size);
  }
  return kilobytes * 1024;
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
  if ((await tool('rm', ['-rf', '--', path], removeTimeoutMs)).failed) {
    throw new Error('the tree cannot be removed');
  }
}
