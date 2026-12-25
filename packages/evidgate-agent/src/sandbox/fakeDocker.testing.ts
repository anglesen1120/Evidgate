// A container runtime for the specs that answers like docker for what the engine runner asks: images,
// networks, containers, attached starts and their exit state. A step can end by itself or be held until
// the runner stops it; every call is kept in order.
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import type { CgroupRoots } from './limits.js';
import type { CommandOptions, CommandResult, ContainerRuntime } from './types.js';

export type StepKind = 'checkout' | 'install' | 'test';

/** What one step's container does when it is started. */
export interface StepBehavior {
  /** Default 0. */
  readonly exitCode?: number;
  /** What the attached command printed. */
  readonly output?: string;
  /** The engine's own account: the kernel killed it for memory. */
  readonly oomKilled?: boolean;
  /** The attached command returns, but the container never left `created`. */
  readonly neverRan?: boolean;
  /** Runs until the runner kills it. */
  readonly hold?: boolean;
  /** With `hold`: ignores TERM, so only KILL ends it. */
  readonly ignoreTerm?: boolean;
  /** The attached command returns while the container still runs; `wait` ends it with this code. */
  readonly exitsOnWait?: number;
  /** Runs when the attached start begins, before the container is running. */
  readonly onStart?: () => void;
}

export interface FakeContainer {
  readonly name: string;
  readonly id: string;
  readonly args: readonly string[];
  readonly labels: readonly string[];
  state: 'created' | 'running' | 'exited';
  exitCode: number;
  oomKilled: boolean;
  end: (() => void) | undefined;
  pendingExit: number | undefined;
}

export interface FakeNetwork {
  readonly name: string;
  readonly id: string;
  readonly args: readonly string[];
  readonly labels: readonly string[];
  readonly connected: string[];
}

export interface FakeDocker extends ContainerRuntime {
  readonly calls: (readonly string[])[];
  readonly options: (CommandOptions | undefined)[];
  readonly containers: Map<string, FakeContainer>;
  readonly networks: Map<string, FakeNetwork>;
  /** Per step; read when the step starts. */
  readonly steps: Partial<Record<StepKind, StepBehavior>>;
  /** Images `image inspect` does not find; a pull makes them present. */
  readonly missingImages: Set<string>;
  /** Containers cannot be removed: `rm` fails and they stay. */
  stuckRemoval: boolean;
  /** Answers first; returning undefined lets the fake answer. */
  intercept: ((args: readonly string[]) => CommandResult | undefined) | undefined;
  /** Every signal sent with `kill`, as `SIGNAL name`. */
  readonly signals: string[];
  /** Steps whose attached start began, in order. */
  readonly attached: StepKind[];
  /** The standard input each step's attached start was given. */
  readonly inputs: Partial<Record<StepKind, string>>;
  /** Steps held now. */
  holding(): number;
}

export const fakePid = 4242;
const groupPath = '/system.slice/job.scope';

function labelsOf(args: readonly string[]): string[] {
  return args.flatMap((arg, index) =>
    args[index - 1] === '--label' && arg !== undefined ? [arg] : [],
  );
}

function valueAfter(args: readonly string[], flag: string): string | undefined {
  const index = args.indexOf(flag);
  return index < 0 ? undefined : args[index + 1];
}

export function stepOf(containerName: string): StepKind | undefined {
  for (const step of ['checkout', 'install', 'test'] as const) {
    if (containerName.endsWith(`-${step}`)) {
      return step;
    }
  }
  return undefined;
}

function matchesFilters(labels: readonly string[], args: readonly string[]): boolean {
  const wanted = args.flatMap((arg, index) =>
    args[index - 1] === '--filter' && arg.startsWith('label=') ? [arg.slice('label='.length)] : [],
  );
  return wanted.every((label) => labels.includes(label));
}

export function createFakeDocker(): FakeDocker {
  const calls: (readonly string[])[] = [];
  const options: (CommandOptions | undefined)[] = [];
  const containers = new Map<string, FakeContainer>();
  const networks = new Map<string, FakeNetwork>();
  const steps: Partial<Record<StepKind, StepBehavior>> = {};
  const missingImages = new Set<string>();
  const signals: string[] = [];
  const attached: StepKind[] = [];
  const inputs: Partial<Record<StepKind, string>> = {};
  let held = 0;
  let sequence = 0xc0de00;

  const fake: FakeDocker = {
    name: 'docker',
    calls,
    options,
    containers,
    networks,
    steps,
    missingImages,
    stuckRemoval: false,
    intercept: undefined,
    signals,
    attached,
    inputs,
    holding: () => held,
    run: async (args, commandOptions = {}) => {
      calls.push([...args]);
      options.push(commandOptions);
      if (commandOptions.signal?.aborted === true) {
        return { code: -1, stdout: '' };
      }
      return fake.intercept?.(args) ?? (await answer(args, commandOptions));
    },
  };

  const ok = (stdout = ''): CommandResult => ({ code: 0, stdout });
  const failure: CommandResult = { code: 1, stdout: '' };

  function find(target: string): FakeContainer | undefined {
    return containers.get(target) ?? [...containers.values()].find((entry) => entry.id === target);
  }

  function finish(container: FakeContainer, code: number, oomKilled = false): void {
    container.state = 'exited';
    container.exitCode = code;
    container.oomKilled = oomKilled;
    container.end?.();
    container.end = undefined;
  }

  async function answer(args: readonly string[], commandOptions: CommandOptions) {
    switch (args[0]) {
      case 'image':
        return missingImages.has(args.at(-1) ?? '') ? failure : ok('sha256:image');
      case 'pull':
        missingImages.delete(args.at(-1) ?? '');
        return ok();
      case 'network':
        return network(args);
      case 'create':
        return create(args);
      case 'start':
        return args.includes('--attach') ? await attach(args, commandOptions) : startDetached(args);
      case 'exec':
        return ok();
      case 'inspect':
        return inspect(args);
      case 'kill':
        return kill(args);
      case 'wait':
        return wait(args);
      case 'rm':
        return remove(args);
      case 'ps':
        return ok(
          [...containers.values()]
            .filter((entry) => matchesFilters(entry.labels, args))
            .map((entry) => `${entry.id}\n`)
            .join(''),
        );
      default:
        return failure;
    }
  }

  function network(args: readonly string[]): CommandResult {
    const name = args.at(-1) ?? '';
    switch (args[1]) {
      case 'create': {
        sequence += 1;
        networks.set(name, {
          name,
          id: sequence.toString(16),
          args: [...args],
          labels: labelsOf(args),
          connected: [],
        });
        return ok();
      }
      case 'connect':
        networks.get(args[2] ?? '')?.connected.push(name);
        return ok();
      case 'ls':
        return ok(
          [...networks.values()]
            .filter((entry) => matchesFilters(entry.labels, args))
            .map((entry) => `${entry.id}\n`)
            .join(''),
        );
      case 'rm':
        for (const [key, entry] of networks) {
          if (args.includes(entry.id)) {
            networks.delete(key);
          }
        }
        return ok();
      default:
        return failure;
    }
  }

  function create(args: readonly string[]): CommandResult {
    const name = valueAfter(args, '--name') ?? '';
    sequence += 1;
    containers.set(name, {
      name,
      id: sequence.toString(16),
      args: [...args],
      labels: labelsOf(args),
      state: 'created',
      exitCode: 0,
      oomKilled: false,
      end: undefined,
      pendingExit: undefined,
    });
    return ok(`${sequence.toString(16)}\n`);
  }

  function startDetached(args: readonly string[]): CommandResult {
    const container = find(args.at(-1) ?? '');
    if (container === undefined) {
      return failure;
    }
    container.state = 'running';
    return ok();
  }

  async function attach(
    args: readonly string[],
    commandOptions: CommandOptions,
  ): Promise<CommandResult> {
    const container = find(args.at(-1) ?? '');
    const step = stepOf(container?.name ?? '');
    if (container === undefined || step === undefined) {
      return failure;
    }
    attached.push(step);
    inputs[step] = commandOptions.input ?? '';
    const behavior = steps[step] ?? {};
    behavior.onStart?.();
    const output = commandOptions.discardOutput === true ? '' : (behavior.output ?? '');
    if (behavior.neverRan === true) {
      return { code: 125, stdout: output };
    }
    container.state = 'running';
    if (behavior.hold === true) {
      held += 1;
      await new Promise<void>((resolve) => {
        container.end = resolve;
      });
      held -= 1;
    } else if (behavior.exitsOnWait !== undefined) {
      container.pendingExit = behavior.exitsOnWait;
    } else {
      finish(container, behavior.exitCode ?? 0, behavior.oomKilled ?? false);
    }
    return { code: container.exitCode, stdout: output };
  }

  function inspect(args: readonly string[]): CommandResult {
    const container = find(args.at(-1) ?? '');
    if (container === undefined) {
      return failure;
    }
    if (args.includes('{{.State.Pid}}')) {
      return ok(container.state === 'running' ? `${String(fakePid)}\n` : '0\n');
    }
    return ok(`${container.state} ${String(container.exitCode)} ${String(container.oomKilled)}\n`);
  }

  function kill(args: readonly string[]): CommandResult {
    const signal = valueAfter(args, '--signal') ?? '';
    const container = find(args.at(-1) ?? '');
    signals.push(`${signal} ${container?.name ?? ''}`);
    if (container === undefined || container.state !== 'running') {
      return failure;
    }
    const ignoring = steps[stepOf(container.name) ?? 'test']?.ignoreTerm === true;
    if (signal === 'KILL' || !ignoring) {
      finish(container, signal === 'KILL' ? 137 : 143);
    }
    return ok();
  }

  /** A command with a time limit that ran out has no code: a running container answers -1. */
  function wait(args: readonly string[]): CommandResult {
    const container = find(args.at(-1) ?? '');
    if (container?.state === 'running') {
      if (container.pendingExit !== undefined) {
        finish(container, container.pendingExit);
        return ok();
      }
      return { code: -1, stdout: '' };
    }
    return ok();
  }

  function remove(args: readonly string[]): CommandResult {
    if (fake.stuckRemoval) {
      return failure;
    }
    for (const target of args.slice(3)) {
      const container = find(target);
      if (container !== undefined) {
        containers.delete(container.name);
      }
    }
    return ok();
  }

  return fake;
}

export interface CounterValues {
  readonly cpuUsec?: number;
  readonly pidsRefused?: number;
  readonly oomKills?: number;
}

/** A fake `/proc` and cgroup tree in which the fake containers' process is in a group of its own. */
export async function writeCgroupTree(
  base: string,
  values: CounterValues = {},
): Promise<CgroupRoots> {
  const roots: CgroupRoots = { proc: join(base, 'proc'), cgroup: join(base, 'cgroup') };
  const group = join(roots.cgroup, groupPath);
  await mkdir(join(roots.proc, String(fakePid)), { recursive: true });
  await mkdir(group, { recursive: true });
  await writeFile(join(roots.proc, String(fakePid), 'cgroup'), `0::${groupPath}\n`);
  await writeFile(join(group, 'cpu.stat'), `usage_usec ${String(values.cpuUsec ?? 1000)}\n`);
  await writeFile(join(group, 'pids.events'), `max ${String(values.pidsRefused ?? 0)}\n`);
  await writeFile(
    join(group, 'memory.events'),
    `low 0\nhigh 0\nmax 0\noom 0\noom_kill ${String(values.oomKills ?? 0)}\n`,
  );
  return roots;
}
