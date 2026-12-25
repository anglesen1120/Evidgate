// Runs one depth-first child process without a shell, in its own process group, and takes
// the whole group down when the command is interrupted or a guard says to stop, so no
// worker, browser or grandchild outlives the command.
import { spawn, spawnSync, type ChildProcess } from 'node:child_process';

import { deferred, type Deferred } from '../deferred.js';

import type { GuardStopReason } from './guard.js';
import type { Io } from '../redact.js';

const stopSignals: readonly NodeJS.Signals[] = ['SIGINT', 'SIGTERM', 'SIGHUP'];
/** How long a stopped child gets to close cleanly after the polite signal, before SIGKILL. */
export const stopGraceMs = 30_000;
/** How long the output pipes are still read once the child itself has exited. */
const pipeWaitMs = 5_000;
/** How often a stopped child's group is checked for the rest of its grace. */
const groupPollMs = 25;

/** Starts the stop guard once the child exists; `stop` ends the child's group. */
export type ChildGuardStart = (stop: (reason: GuardStopReason) => void) => (() => void) | void;

export interface ChildRunOptions {
  /** Executable to run; this Node binary by default. */
  readonly command?: string;
  readonly args: readonly string[];
  readonly cwd: string;
  readonly env: NodeJS.ProcessEnv;
  /** Where the child's stdout and stderr go. */
  readonly output: Io['stdout'];
  readonly errorOutput: Io['stderr'];
  /** When set, the child gets an IPC channel and this receives what it sends. */
  readonly onMessage?: (message: unknown, reply: (answer: Record<string, unknown>) => void) => void;
  /**
   * Awaited before the time limit sends its stop signal, so the `stopped-by` marker is on
   * disk first. A rejection is ignored here; the caller reports its own warning and the
   * stop still runs.
   */
  readonly beforeTimeoutStop?: () => Promise<void> | void;
  /** How long the child gets after the polite signal before SIGKILL. */
  readonly graceMs?: number;
  readonly pipeWaitMs?: number;
  /**
   * Starts the cancellation / time-limit guard. It receives `stop`, which only reaches a
   * child that is still running; the returned function ends the guard when the child exits.
   */
  readonly guard?: ChildGuardStart;
}

export interface ChildRunResult {
  readonly code: number | null;
  readonly signal: NodeJS.Signals | null;
  /** A stop signal reached this command while the child ran. */
  readonly interrupted: boolean;
  /** Set only when a guard stop reached a child that had not finished. */
  readonly stoppedBy?: GuardStopReason;
}

interface ChildState {
  exited: boolean;
  interrupted: boolean;
  stoppedBy: GuardStopReason | undefined;
  grace: NodeJS.Timeout | undefined;
  graceDeadlineAt: number | undefined;
  endGuard: (() => void) | undefined;
}

interface ChildObservation {
  readonly ended: Deferred<ChildExit>;
  readonly closed: Deferred<void>;
}

interface ChildExit {
  readonly code: number | null;
  readonly signal: NodeJS.Signals | null;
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

function spawnChild(options: ChildRunOptions): { child: ChildProcess; posix: boolean } {
  const posix = process.platform !== 'win32';
  const child = spawn(options.command ?? process.execPath, [...options.args], {
    cwd: options.cwd,
    env: options.env,
    // Its own group, so a signal reaches its workers and children and nothing else.
    detached: posix,
    stdio: ['ignore', 'pipe', 'pipe', ...(options.onMessage === undefined ? [] : ['ipc' as const])],
  });
  return { child, posix };
}

function observeChild(
  child: ChildProcess,
  state: ChildState,
  posix: boolean,
  graceMs: number,
): ChildObservation {
  const ended = deferred<ChildExit>();
  const closed = deferred<void>();
  child.on('error', ended.reject);
  // A process that exits while something it started still holds its pipes never emits `close`.
  child.on('exit', (code, signal) => {
    state.exited = true;
    state.endGuard?.();
    state.endGuard = undefined;
    void settleExit(child, posix, state, graceMs).then(
      () => ended.resolve({ code, signal }),
      ended.reject,
    );
  });
  child.on('close', () => closed.resolve());
  return { ended, closed };
}

function groupAlive(child: ChildProcess): boolean {
  const { pid } = child;
  if (pid === undefined) return false;
  try {
    process.kill(-pid, 0);
    return true;
  } catch (error) {
    // The group is empty; macOS says EPERM when only exiting processes are left.
    const code = error instanceof Error && 'code' in error ? error.code : undefined;
    return code !== 'ESRCH' && code !== 'EPERM';
  }
}

async function reapStoppedGroup(child: ChildProcess, deadlineAt: number): Promise<void> {
  while (groupAlive(child)) {
    const left = deadlineAt - Date.now();
    if (left <= 0) {
      killTree(child, 'SIGKILL');
      return;
    }
    await new Promise<void>((resolve) => setTimeout(resolve, Math.min(groupPollMs, left)));
  }
}

async function settleExit(
  child: ChildProcess,
  posix: boolean,
  state: ChildState,
  graceMs: number,
): Promise<void> {
  if (!posix) return;
  if (!state.interrupted && state.stoppedBy === undefined) {
    killTree(child, 'SIGKILL');
    return;
  }
  // A stop already started: the direct child may exit first, but its group keeps the rest
  // of the grace and is only killed once that grace runs out.
  if (state.grace !== undefined) {
    clearTimeout(state.grace);
    state.grace = undefined;
  }
  await reapStoppedGroup(child, state.graceDeadlineAt ?? Date.now() + graceMs);
}

function wireChild(child: ChildProcess, options: ChildRunOptions): void {
  child.stdout?.setEncoding('utf8').on('data', (text: string) => options.output(text));
  child.stderr?.setEncoding('utf8').on('data', (text: string) => options.errorOutput(text));
  const { onMessage } = options;
  if (onMessage === undefined) return;
  child.on('message', (message) => {
    onMessage(message, (answer) => {
      // A reply to a child that has gone is dropped; its pending upload died with it.
      if (child.connected) child.send(answer, () => undefined);
    });
  });
}

function armKill(child: ChildProcess, state: ChildState, graceMs: number): void {
  if (state.grace !== undefined) return;
  state.graceDeadlineAt = Date.now() + graceMs;
  state.grace = setTimeout(() => {
    state.grace = undefined;
    if (!state.exited) killTree(child, 'SIGKILL');
  }, graceMs);
}

function stillRunning(child: ChildProcess, state: ChildState): boolean {
  return !state.exited && child.exitCode === null && child.signalCode === null;
}

function interruptChild(
  child: ChildProcess,
  posix: boolean,
  state: ChildState,
  graceMs: number,
): void {
  if (state.interrupted) {
    killTree(child, 'SIGKILL');
    return;
  }
  if (!stillRunning(child, state)) {
    // The direct child exited during a guard stop, but its group is still within the grace.
    // A user signal ends that grace at once instead of waiting for the timer.
    if (posix && state.stoppedBy !== undefined && groupAlive(child)) {
      state.interrupted = true;
      killTree(child, 'SIGKILL');
    }
    return;
  }
  state.interrupted = true;
  // On Windows the console already delivered the event to the child.
  if (posix) killTree(child, 'SIGINT');
  armKill(child, state, graceMs);
}

function applyGuardStop(
  child: ChildProcess,
  posix: boolean,
  state: ChildState,
  graceMs: number,
  reason: GuardStopReason,
): void {
  if (state.stoppedBy !== undefined || !stillRunning(child, state)) return;
  state.stoppedBy = reason;
  // SIGINT is the signal Playwright handles, so it can stop its webServer and workers.
  if (posix) killTree(child, 'SIGINT');
  else killTree(child, 'SIGKILL');
  armKill(child, state, graceMs);
}

/**
 * A child that exits at the same moment the watchdog fires is not a timeout: Node may not
 * have delivered the exit event yet, so the stop waits one setImmediate (the poll phase runs
 * before check) and re-checks whether the child is still running.
 */
async function stopForTimeout(
  child: ChildProcess,
  posix: boolean,
  state: ChildState,
  graceMs: number,
  options: ChildRunOptions,
): Promise<void> {
  // One setImmediate lets an exit at the same moment arrive before the timeout is decided.
  await new Promise<void>((resolve) => setImmediate(resolve));
  if (state.stoppedBy !== undefined || !stillRunning(child, state)) return;
  state.stoppedBy = 'shard_timeout';
  try {
    const prepared = options.beforeTimeoutStop?.();
    if (prepared !== undefined) await prepared;
  } catch {
    // The hook reports its own warning; a failed marker write must not skip the stop.
  }
  // A user signal during the hook already sent SIGINT and armed the grace.
  if (state.interrupted) return;
  if (posix) killTree(child, 'SIGINT');
  else killTree(child, 'SIGKILL');
  // A child that exited while the hook ran is reaped by its exit handler; a timer armed now
  // would only keep the CLI open for the whole grace.
  if (!state.exited) armKill(child, state, graceMs);
}

function guardStop(
  child: ChildProcess,
  posix: boolean,
  state: ChildState,
  graceMs: number,
  reason: GuardStopReason,
  options: ChildRunOptions,
): void {
  if (reason !== 'shard_timeout') {
    applyGuardStop(child, posix, state, graceMs, reason);
    return;
  }
  void stopForTimeout(child, posix, state, graceMs, options);
}

function startGuard(
  child: ChildProcess,
  options: ChildRunOptions,
  posix: boolean,
  state: ChildState,
): void {
  if (options.guard === undefined) return;
  const graceMs = options.graceMs ?? stopGraceMs;
  try {
    const end = options.guard((reason) => guardStop(child, posix, state, graceMs, reason, options));
    state.endGuard = end ?? undefined;
  } catch (error) {
    // A guard that cannot start must not leave the child running unobserved.
    if (posix) killTree(child, 'SIGKILL');
    throw error;
  }
}

async function finishOutput(
  child: ChildProcess,
  closed: Deferred<void>,
  waitMs: number,
): Promise<void> {
  // Something the child detached may hold the pipes open for as long as it lives.
  const abandon = setTimeout(() => {
    child.stdout?.destroy();
    child.stderr?.destroy();
    if (child.connected) child.disconnect();
    closed.resolve();
  }, waitMs);
  try {
    await closed.promise;
  } finally {
    clearTimeout(abandon);
  }
}

export async function runChild(options: ChildRunOptions): Promise<ChildRunResult> {
  const { child, posix } = spawnChild(options);
  const state: ChildState = {
    exited: false,
    interrupted: false,
    stoppedBy: undefined,
    grace: undefined,
    graceDeadlineAt: undefined,
    endGuard: undefined,
  };
  const graceMs = options.graceMs ?? stopGraceMs;
  const { ended, closed } = observeChild(child, state, posix, graceMs);
  const interrupt = (): void => interruptChild(child, posix, state, graceMs);
  for (const signal of stopSignals) process.on(signal, interrupt);
  try {
    wireChild(child, options);
    startGuard(child, options, posix, state);
    const result = await ended.promise;
    await finishOutput(child, closed, options.pipeWaitMs ?? pipeWaitMs);
    return {
      ...result,
      interrupted: state.interrupted,
      ...(state.stoppedBy === undefined ? {} : { stoppedBy: state.stoppedBy }),
    };
  } finally {
    state.endGuard?.();
    clearTimeout(state.grace);
    for (const signal of stopSignals) process.off(signal, interrupt);
  }
}
