// Watches one step's container against the limits the container engine cannot enforce on its own
// (CPU time, refused forks, memory kills, workspace size) and stops a container in steps. The
// counters come from the container's cgroup on a Linux host with cgroup v2.
import { isAbsolute, join, relative, resolve, sep } from 'node:path';

import { readFileBounded } from '@evidgate/cli/shared';

import type { Clock } from '../clock.js';

import type { CommandResult, ContainerRuntime } from './types.js';

export interface CgroupRoots {
  readonly proc: string;
  readonly cgroup: string;
}

export const defaultCgroupRoots: CgroupRoots = { proc: '/proc', cgroup: '/sys/fs/cgroup' };

export interface Usage {
  readonly cpuUsec: number;
  /** How often the group refused a new process because of its process limit. */
  readonly pidsRefused: number;
  readonly oomKills: number;
}

export type Breach = 'cpu_time' | 'processes' | 'memory' | 'workspace_size' | 'unreadable';

const maxCounterFileBytes = 16 * 1024;
// A file that vanished or is empty belongs to a process or group that ended, not to a broken host.
const goneErrnos: Record<string, true> = { ENOENT: true, ESRCH: true, ENODEV: true };

async function readCounterFile(path: string): Promise<string | undefined> {
  const read = await readFileBounded(path, maxCounterFileBytes);
  if (read.ok) {
    return new TextDecoder().decode(read.bytes);
  }
  const { failure } = read;
  if (
    failure.kind === 'empty' ||
    (failure.kind === 'unreadable' && goneErrnos[failure.errno] === true)
  ) {
    return undefined;
  }
  throw new Error(`cgroup file unreadable: ${failure.kind}`);
}

/** The directory of the group a process is in, which must lie inside the cgroup root. */
function groupDirectory(cgroupRoot: string, membership: string): string {
  const line = membership.split('\n').find((candidate) => candidate.startsWith('0::'));
  if (line === undefined) {
    throw new Error('process is not in a cgroup v2 group');
  }
  const group = line.slice(3);
  // The root group holds the whole host: its counters say nothing about one container.
  if (group === '/' || !group.startsWith('/')) {
    throw new Error('process is not in a group of its own');
  }
  const root = resolve(cgroupRoot);
  const directory = resolve(root, `.${group}`);
  const inside = relative(root, directory);
  if (inside === '' || inside === '..' || inside.startsWith(`..${sep}`) || isAbsolute(inside)) {
    throw new Error('cgroup path leaves the cgroup root');
  }
  return directory;
}

function counter(text: string, key: string): number {
  for (const line of text.split('\n')) {
    const parts = line
      .trim()
      .split(/\s+/)
      .filter((part) => part.length > 0);
    if (parts[0] !== key) {
      continue;
    }
    const value = parts[1];
    if (parts.length !== 2 || value === undefined || !/^\d+$/.test(value)) {
      throw new Error(`cgroup counter malformed: ${key}`);
    }
    const parsed = Number(value);
    if (!Number.isSafeInteger(parsed)) {
      throw new Error(`cgroup counter malformed: ${key}`);
    }
    return parsed;
  }
  throw new Error(`cgroup counter missing: ${key}`);
}

/** `undefined` when the process or its group is gone; an error when what it reads cannot be trusted. */
export async function readUsage(
  pid: number,
  roots: CgroupRoots = defaultCgroupRoots,
): Promise<Usage | undefined> {
  const membership = await readCounterFile(join(roots.proc, String(pid), 'cgroup'));
  if (membership === undefined) {
    return undefined;
  }
  const directory = groupDirectory(roots.cgroup, membership);
  const [cpu, pids, memory] = await Promise.all(
    ['cpu.stat', 'pids.events', 'memory.events'].map((name) =>
      readCounterFile(join(directory, name)),
    ),
  );
  if (cpu === undefined || pids === undefined || memory === undefined) {
    return undefined;
  }
  return {
    cpuUsec: counter(cpu, 'usage_usec'),
    pidsRefused: counter(pids, 'max'),
    oomKills: counter(memory, 'oom_kill'),
  };
}

export interface WatchOptions {
  readonly runtime: ContainerRuntime;
  readonly container: string;
  readonly clock: Clock;
  /** Ends the watch. */
  readonly signal: AbortSignal;
  readonly cpuBudgetUsec?: number | undefined;
  readonly workspaceBudgetBytes: number;
  /** May take long; the watch never runs two at once. */
  readonly measureWorkspace: (signal?: AbortSignal) => Promise<number>;
  /** The job's stop: a stopped step is not measured any more. */
  readonly stopped?: AbortSignal | undefined;
  /** Called at most once per watch. */
  readonly onBreach: (limit: Breach) => void;
  readonly roots?: CgroupRoots | undefined;
}

const pollMs = 250;
const measureGapMs = 2000;
// A few misses in a row can be a container that is just ending; a long run of them is a limit
// that cannot be checked.
const unreadableAfter = 5;
// A runtime that does not answer a short command must not hold up a stop for ever.
const stopCommandTimeoutMs = 10_000;

/** The container's process id, 0 while it has none, or `unknown` when the runtime does not say. */
async function findPid(runtime: ContainerRuntime, container: string): Promise<number | 'unknown'> {
  let result: CommandResult;
  try {
    result = await runtime.run(['inspect', '--format', '{{.State.Pid}}', container], {
      timeoutMs: stopCommandTimeoutMs,
    });
  } catch {
    return 'unknown';
  }
  const text = result.stdout.trim();
  if (result.code !== 0 || !/^\d+$/.test(text)) {
    return 'unknown';
  }
  const pid = Number(text);
  return Number.isSafeInteger(pid) ? pid : 'unknown';
}

class StepWatch {
  private pid: number | undefined;
  private cpuUsec = 0;
  private misses = 0;
  private reported = false;
  private measuring: Promise<void> | undefined;
  private lastMeasured: number | undefined;
  private readonly roots: CgroupRoots;
  private readonly stop = new AbortController();

  constructor(private readonly options: WatchOptions) {
    this.roots = options.roots ?? defaultCgroupRoots;
  }

  async run(): Promise<{ cpuUsec: number }> {
    const { clock, signal } = this.options;
    const sleepSignal = AbortSignal.any([signal, this.stop.signal]);
    while (!signal.aborted && !this.reported) {
      try {
        await this.poll();
      } catch {
        // A broken runtime makes the counters unreadable; the watch still resolves.
        this.miss();
      }
      this.measureWhenDue();
      if (this.reported) {
        break;
      }
      try {
        await clock.sleep(pollMs, sleepSignal);
      } catch {
        // The sleep ends when the caller aborts or a breach stops the watch.
        break;
      }
    }
    await this.measuring;
    if (!this.reported) {
      // A writer that was fast between two measurements is still caught at the end.
      await this.measure();
    }
    return { cpuUsec: this.cpuUsec };
  }

  private breach(limit: Breach): void {
    if (this.reported) {
      return;
    }
    this.reported = true;
    this.stop.abort();
    try {
      this.options.onBreach(limit);
    } catch {
      // The watch resolves even when the reporter throws; the breach is already recorded.
    }
  }

  private async poll(): Promise<void> {
    if (this.pid === undefined) {
      const found = await findPid(this.options.runtime, this.options.container);
      if (found === 'unknown') {
        this.miss();
        return;
      }
      if (found === 0) {
        // Not started yet, or already ended: nothing to read and nothing missing.
        this.misses = 0;
        return;
      }
      this.pid = found;
    }
    let usage: Usage | undefined;
    try {
      usage = await readUsage(this.pid, this.roots);
    } catch {
      usage = undefined;
    }
    if (usage === undefined) {
      // The container is running by its engine's word, so a counter that cannot be read counts.
      this.miss();
      return;
    }
    this.misses = 0;
    this.cpuUsec = usage.cpuUsec;
    this.check(usage);
  }

  private miss(): void {
    this.pid = undefined;
    this.misses += 1;
    if (this.misses >= unreadableAfter) {
      this.breach('unreadable');
    }
  }

  private check(usage: Usage): void {
    const { cpuBudgetUsec } = this.options;
    if (cpuBudgetUsec !== undefined && usage.cpuUsec > cpuBudgetUsec) {
      this.breach('cpu_time');
    } else if (usage.pidsRefused > 0) {
      this.breach('processes');
    } else if (usage.oomKills > 0) {
      this.breach('memory');
    }
  }

  private measureWhenDue(): void {
    if (this.measuring !== undefined || this.reported) {
      return;
    }
    const { clock } = this.options;
    if (this.lastMeasured !== undefined && clock.elapsed() - this.lastMeasured < measureGapMs) {
      return;
    }
    this.measuring = this.measure().then(() => {
      this.measuring = undefined;
    });
  }

  private stopped(): boolean {
    return this.options.stopped?.aborted === true;
  }

  private async measure(): Promise<void> {
    if (this.stopped()) {
      return;
    }
    try {
      const bytes = await this.options.measureWorkspace(this.options.stopped);
      // Written so that a number that is not one counts as over.
      if (!(bytes <= this.options.workspaceBudgetBytes)) {
        this.breach('workspace_size');
      }
    } catch {
      // A workspace that cannot be measured is a limit that cannot be checked, unless the
      // measuring was cut short by the job's stop.
      if (!this.stopped()) {
        this.breach('workspace_size');
      }
    }
    this.lastMeasured = this.options.clock.elapsed();
  }
}

/**
 * Resolves, never rejects, once the signal aborts or after one breach was reported, with the CPU
 * time last seen.
 */
export function watchStep(options: WatchOptions): Promise<{ cpuUsec: number }> {
  return new StepWatch(options).run();
}

async function runQuietly(
  runtime: ContainerRuntime,
  args: readonly string[],
  timeoutMs: number = stopCommandTimeoutMs,
): Promise<{ code: number }> {
  try {
    return await runtime.run(args, { discardOutput: true, timeoutMs });
  } catch {
    return { code: -1 };
  }
}

/** TERM, a grace period, KILL when it did not end, then removal. It never rejects. */
export async function stopContainer(
  runtime: ContainerRuntime,
  name: string,
  options: { readonly graceMs: number },
): Promise<void> {
  await runQuietly(runtime, ['kill', '--signal', 'TERM', name]);
  const ended = await runQuietly(runtime, ['wait', name], options.graceMs);
  if (ended.code !== 0) {
    await runQuietly(runtime, ['kill', '--signal', 'KILL', name]);
  }
  await runQuietly(runtime, ['rm', '-f', '-v', name]);
}
