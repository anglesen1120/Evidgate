// The job runner over real host directories with a stub engine: what its tests share.
import { lstat } from 'node:fs/promises';
import { join } from 'node:path';

import { validJobSpec, type AgentDouble } from './agentFixture.testing.js';
import type { Delivered, DeliverInput } from './delivery/deliver.js';
import { type JobRunnerOptions } from './jobRunner.js';
import { checkJobSpec, type JobPlan } from './jobspec.js';
import type { JobContext } from './runJob.js';
import { runInWorkspace, type Sandbox, type SandboxJob } from './sandbox/start.js';
import type { EngineResult } from './sandbox/types.js';
import { openWorkspaces } from './sandbox/workspace.js';
import { SecretValue } from './secrets.js';
import type { Session } from './session.js';

const uid = typeof process.getuid === 'function' ? process.getuid() : 0;
export const jobId = '018f0000-0000-7000-8000-00000000b9e1';
export const runId = '01234567-89ab-cdef-0123-456789abcdef';
const manifestHash = `sha256:${'a'.repeat(64)}`;

export interface Watch {
  readonly sandbox: Sandbox;
  readonly root: string;
  readonly runs: SandboxJob[];
  opens: number;
  setResult(result: EngineResult): void;
  close(): Promise<void>;
}

let roots = 0;

export async function watchSandbox(
  world: AgentDouble,
  result: EngineResult = { kind: 'finished', exitCode: 0 },
): Promise<Watch> {
  roots += 1;
  const root = join(world.scratch.path(), `workspaces-${String(roots)}`);
  const workspaces = await openWorkspaces({ root, uid, log: () => undefined });
  let current = result;
  const runs: SandboxJob[] = [];
  const watch: Watch = {
    root,
    runs,
    opens: 0,
    sandbox: {
      directories: async (id) => {
        watch.opens += 1;
        return workspaces.openJob(id);
      },
      run: (job, afterRun) => {
        runs.push(job);
        const engine = { run: () => Promise.resolve(current) };
        return runInWorkspace(engine, workspaces, job, () => undefined, afterRun);
      },
      close: () => workspaces.close(),
    },
    setResult: (next) => {
      current = next;
    },
    close: () => workspaces.close(),
  };
  return watch;
}

export function planOf(spec: unknown = validJobSpec()): JobPlan {
  const checked = checkJobSpec(spec);
  if (!checked.ok) {
    throw new Error('the test spec is not valid');
  }
  return checked.plan;
}

export function claimed(): JobContext['claim'] {
  return {
    jobId,
    leaseId: 'lease-1',
    epoch: 1,
    expiresAt: '2030-01-01T00:00:00.000Z',
    heartbeatMs: 2000,
    spec: validJobSpec(),
    producerId: 'shard-1',
    shard: 1,
    manifestHash,
    disabledKinds: [],
    attemptOffset: 0,
  };
}

export function contextOf(plan: JobPlan, signal?: AbortSignal): JobContext {
  return {
    jobId,
    epoch: 1,
    claim: claimed(),
    plan,
    secrets: new Map(),
    signal: signal ?? new AbortController().signal,
  };
}

const fakeSession: Session = {
  token: () => Promise.resolve('tk-0'),
  forget: () => undefined,
  signIn: () => Promise.resolve({}),
  call: () => Promise.reject(new Error('the test session is not called')),
};

export function options(
  world: AgentDouble,
  watch: Watch,
  deliver: JobRunnerOptions['deliver'],
  extra: Pick<JobRunnerOptions, 'collect'> = {},
): JobRunnerOptions {
  return {
    sandbox: watch.sandbox,
    apiUrl: 'http://evidgate.test',
    session: fakeSession,
    clock: world.clock,
    log: world.log.log,
    deliveryTimeoutMs: 60_000,
    ...(deliver === undefined ? {} : { deliver }),
    ...extra,
  };
}

export function recordingDeliver(answer: (input: DeliverInput) => Delivered | Promise<Delivered>): {
  readonly deliver: NonNullable<JobRunnerOptions['deliver']>;
  readonly calls: DeliverInput[];
} {
  const calls: DeliverInput[] = [];
  return {
    calls,
    deliver: async (input) => {
      calls.push(input);
      return answer(input);
    },
  };
}

export async function missing(path: string): Promise<boolean> {
  try {
    await lstat(path);
    return false;
  } catch {
    return true;
  }
}

export function secretsOf(): ReadonlyMap<string, SecretValue> {
  return new Map([['token', new SecretValue('secret-value-1234567890abcdef')]]);
}
