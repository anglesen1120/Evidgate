// One step's container from creation to removal: started with its input, watched against the job's
// limits, stopped by the ladder when the job has to stop, and its real exit state read afterwards.
import type { Clock } from '../clock.js';

import { createArgs, type ContainerSpec } from './containerArgs.js';
import type { JobStop } from './jobStop.js';
import { stopContainer, watchStep, type Breach, type CgroupRoots } from './limits.js';
import type { Step } from './steps.js';
import type { ContainerRuntime } from './types.js';

const commandTimeoutMs = 60_000;
// How long the attached command may still run after its container was stopped and removed.
const detachMs = 2000;

export interface StepLimits {
  readonly wallMs: number;
  /** Undefined when the job's document sets no CPU time. */
  readonly cpuUsec?: number;
  readonly workspaceBytes: number;
  readonly graceMs: number;
}

export interface StepRunOptions {
  readonly runtime: ContainerRuntime;
  readonly clock: Clock;
  readonly stop: JobStop;
  readonly spec: ContainerSpec;
  readonly step: Step;
  readonly limits: StepLimits;
  readonly measureWorkspace: (signal?: AbortSignal) => Promise<number>;
  readonly roots?: CgroupRoots;
}

export interface StepOutcome {
  /** Undefined when the job was stopped or the container never ran. */
  readonly exitCode?: number;
  readonly output: string;
  readonly cpuUsec: number;
  readonly wallMs: number;
}

export async function runStep(options: StepRunOptions): Promise<StepOutcome> {
  const { runtime, spec, step, stop, clock } = options;
  const created = await runtime.run(createArgs(spec), {
    timeoutMs: commandTimeoutMs,
    discardOutput: true,
  });
  if (created.code !== 0) {
    stop.stop({ kind: 'setup_failed', phase: step.name, code: 'container_failed' });
  }
  if (stop.reason !== undefined) {
    return { output: '', cpuUsec: 0, wallMs: 0 };
  }
  const startedAt = clock.elapsed();
  const { output, cpuUsec } = await watched(options);
  const wallMs = clock.elapsed() - startedAt;
  if (stop.reason !== undefined) {
    return { output, cpuUsec, wallMs };
  }
  const exitCode = await exitState(options);
  await runtime.run(['rm', '-f', '-v', spec.name], {
    timeoutMs: commandTimeoutMs,
    discardOutput: true,
  });
  return { ...(exitCode === undefined ? {} : { exitCode }), output, cpuUsec, wallMs };
}

/** Runs the container to its end with the wall clock and the limit watch beside it. */
async function watched(options: StepRunOptions): Promise<{ output: string; cpuUsec: number }> {
  const { runtime, spec, step, stop, limits } = options;
  const over = new AbortController();
  const detach = new AbortController();
  stop.after(limits.wallMs, 'wall_clock', over.signal);
  const watch = watchStep({
    runtime,
    container: spec.name,
    clock: options.clock,
    signal: over.signal,
    ...(limits.cpuUsec === undefined ? {} : { cpuBudgetUsec: limits.cpuUsec }),
    workspaceBudgetBytes: limits.workspaceBytes,
    measureWorkspace: options.measureWorkspace,
    stopped: stop.signal,
    onBreach: (breach) => {
      report(stop, step, breach);
    },
    ...(options.roots === undefined ? {} : { roots: options.roots }),
  });
  let detachTimer: NodeJS.Timeout | undefined;
  let stopped: Promise<void> | undefined;
  const onStop = (): void => {
    stopped = stopContainer(runtime, spec.name, { graceMs: limits.graceMs }).then(() => {
      detachTimer = setTimeout(() => {
        detach.abort();
      }, detachMs);
    });
  };
  stop.signal.addEventListener('abort', onStop, { once: true });
  const attached = await runtime.run(['start', '--attach', '--interactive', spec.name], {
    input: step.input,
    signal: detach.signal,
    // The test's output is job data and is never read.
    discardOutput: step.name === 'test',
  });
  // A container can outlive the attached command; the limits stay on until it has ended.
  if (!stop.signal.aborted && (await inspectState(options)).startsWith('running')) {
    await runtime.run(['wait', spec.name], { signal: stop.signal });
  }
  stop.signal.removeEventListener('abort', onStop);
  over.abort();
  const { cpuUsec } = await watch;
  await stopped;
  clearTimeout(detachTimer);
  return { output: attached.stdout, cpuUsec };
}

function report(stop: JobStop, step: Step, breach: Breach): void {
  if (breach === 'unreadable') {
    stop.stop({ kind: 'setup_failed', phase: step.name, code: 'limits_unreadable' });
  } else {
    stop.breach(breach);
  }
}

/** The container's state as `status exitCode oomKilled`; empty when the runtime does not say. */
async function inspectState({ runtime, spec }: StepRunOptions): Promise<string> {
  const format = '{{.State.Status}} {{.State.ExitCode}} {{.State.OOMKilled}}';
  const state = await runtime.run(['inspect', '--format', format, spec.name], {
    timeoutMs: commandTimeoutMs,
  });
  return state.stdout.trim();
}

/**
 * The exit code from the container's own state, which the attached command can miss. A container
 * that never ran has no exit code to report.
 */
async function exitState(options: StepRunOptions): Promise<number | undefined> {
  const { step, stop } = options;
  const [status, code, oomKilled] = (await inspectState(options)).split(' ');
  if (oomKilled === 'true') {
    stop.breach('memory');
    return undefined;
  }
  if (status !== 'exited') {
    stop.stop({ kind: 'setup_failed', phase: step.name, code: 'start_failed' });
    return undefined;
  }
  return Number(code);
}
