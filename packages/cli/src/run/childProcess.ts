// Runs one Playwright process without a shell, and takes the whole process group down with it
// when the command is interrupted, so no worker or browser outlives the command.
import { spawn, spawnSync, type ChildProcess } from 'node:child_process';

import { deferred } from '../deferred.js';

import type { Io } from '../redact.js';

const stopSignals: readonly NodeJS.Signals[] = ['SIGINT', 'SIGTERM', 'SIGHUP'];
/** How long Playwright gets to close its browsers after the first stop signal. */
const stopGraceMs = 30_000;
/** How long the output pipes are still read once Playwright itself has exited. */
const pipeWaitMs = 5_000;

export interface ChildRunOptions {
  /** Node arguments: the Playwright entry script first, then its own arguments. */
  readonly args: readonly string[];
  readonly cwd: string;
  readonly env: Record<string, string>;
  /** Where the child's stdout and stderr go. */
  readonly output: Io['stdout'];
  readonly errorOutput: Io['stderr'];
  /** When set, the child gets an IPC channel and this receives what it sends. */
  readonly onMessage?: (message: unknown, reply: (answer: Record<string, unknown>) => void) => void;
  readonly graceMs?: number;
  readonly pipeWaitMs?: number;
}

export interface ChildRunResult {
  readonly code: number | null;
  readonly signal: NodeJS.Signals | null;
  /** A stop signal reached this command while the child ran. */
  readonly interrupted: boolean;
}

/** Kills the child and everything it started. */
function killTree(child: ChildProcess, signal: NodeJS.Signals): void {
  const { pid } = child;
  if (pid === undefined) return;
  if (process.platform === 'win32') {
    spawnSync('taskkill', ['/pid', String(pid), '/T', '/F'], { stdio: 'ignore' });
    return;
  }
  try {
    process.kill(-pid, signal);
  } catch (error) {
    // The group is already empty; macOS says EPERM when only exiting processes are left.
    const code = error instanceof Error && 'code' in error ? error.code : undefined;
    if (code !== 'ESRCH' && code !== 'EPERM') throw error;
  }
}

export async function runChild(options: ChildRunOptions): Promise<ChildRunResult> {
  const { onMessage } = options;
  const posix = process.platform !== 'win32';
  const child = spawn(process.execPath, [...options.args], {
    cwd: options.cwd,
    env: options.env,
    // Its own group, so a signal reaches its workers and browsers and nothing else.
    detached: posix,
    stdio: ['ignore', 'pipe', 'pipe', ...(onMessage === undefined ? [] : ['ipc' as const])],
  });

  let interrupted = false;
  let grace: NodeJS.Timeout | undefined;
  const stop = (): void => {
    if (interrupted) {
      killTree(child, 'SIGKILL');
      return;
    }
    interrupted = true;
    // On Windows the console already delivered the event to the child.
    if (posix) killTree(child, 'SIGINT');
    grace = setTimeout(() => killTree(child, 'SIGKILL'), options.graceMs ?? stopGraceMs);
  };
  for (const signal of stopSignals) process.on(signal, stop);

  child.stdout?.setEncoding('utf8').on('data', (text: string) => options.output(text));
  child.stderr?.setEncoding('utf8').on('data', (text: string) => options.errorOutput(text));
  if (onMessage !== undefined) {
    child.on('message', (message) => {
      onMessage(message, (answer) => {
        // A reply to a child that has gone is dropped; its pending upload died with it.
        if (child.connected) child.send(answer, () => undefined);
      });
    });
  }

  const ended = deferred<Omit<ChildRunResult, 'interrupted'>>();
  child.on('error', ended.reject);
  // A process that exits while something it started still holds its pipes never emits `close`.
  child.on('exit', (code, signal) => {
    if (posix) killTree(child, 'SIGKILL');
    ended.resolve({ code, signal });
  });
  const closed = deferred<void>();
  child.on('close', () => closed.resolve());
  try {
    const result = await ended.promise;
    // Something the tests detached may hold the pipes open for as long as it lives.
    const abandon = setTimeout(() => {
      child.stdout?.destroy();
      child.stderr?.destroy();
      if (child.connected) child.disconnect();
      closed.resolve();
    }, options.pipeWaitMs ?? pipeWaitMs);
    await closed.promise;
    clearTimeout(abandon);
    return { ...result, interrupted };
  } finally {
    clearTimeout(grace);
    for (const signal of stopSignals) process.off(signal, stop);
  }
}
