// The fixtures the agent specs share: a valid JobSpec, a configuration file, and a fake-clock world
// with one double that stops the test when the client broke the contract.
import { createPrivateKey, type KeyObject } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';

import { afterEach, beforeEach } from 'vitest';

import type { AgentOptions } from './agent.js';
import { ecKey, type GeneratedKey } from './agentKeys.testing.js';
import type { AgentConfig } from './config.js';
import type { Clock } from './clock.js';
import { loadConfig } from './config.js';
import { createFakeClock, type FakeClock } from './fakeClock.testing.js';
import { openDouble, type FakeApi } from './fakeApi.testing.js';
import type { JobRunner } from './runJob.js';
import { createLogSink, type LogSink } from './logSink.testing.js';
import { useScratchDirectory, type ScratchDirectory } from './scratchDirectory.testing.js';

/** The identity of every spec; a lower-case UUID. */
export const identityId = '0192f0c1-0000-7000-8000-0000000000a1';

export interface JobSpecOptions {
  readonly secretRefs?: readonly string[];
}

/** The minimal JobSpec the contract admits, with whatever secret references the test names. */
export function validJobSpec(options: JobSpecOptions = {}): Record<string, unknown> {
  return {
    schema_version: 1,
    run_namespace: 'run-0123456789abcdef0123456789abcdef',
    side_effecting: false,
    repo: 'https://git.example.com/org/repo',
    commit: 'b'.repeat(40),
    suite_revision_id: '0192f0c1-0000-7000-8000-000000000001',
    app_digest: `sha256:${'c'.repeat(64)}`,
    environment_revision_id: '0192f0c1-0000-7000-8000-000000000002',
    engine: {
      family: 'playwright',
      version: '1.57.0',
      image_digest: `sha256:${'a'.repeat(64)}`,
    },
    queue_timeout_s: 600,
    execution_timeout_s: 3600,
    limits: { memory_mb: 2048, wall_clock_s: 3600 },
    secret_refs: [...(options.secretRefs ?? [])],
    artifact_policy: {
      allow_paths: [],
      max_bytes: 1_048_576,
      kinds: [],
      default_sensitivity: 'normal',
    },
    prepare: [],
    execute: [{ operation: 'run_tests', params: { selectors: [] } }],
    collect: [],
    cleanup: [],
  };
}

/** A JobSpec the contract refuses: the selectors member holds a string, not a list. */
export function invalidJobSpec(selectors: string): Record<string, unknown> {
  return {
    ...validJobSpec(),
    execute: [{ operation: 'run_tests', params: { selectors } }],
  };
}

export interface ConfigInput {
  readonly apiUrl: string;
  readonly keyFile: string;
  readonly secrets?: Readonly<Record<string, string>>;
  readonly id?: string;
}

/** `evidgate-agent.yaml` with relative key and secret paths resolved by the caller. */
export function configYaml(input: ConfigInput): string {
  const secrets = Object.entries(input.secrets ?? {});
  const secretLines =
    secrets.length === 0
      ? ['secrets: {}']
      : ['secrets:', ...secrets.flatMap(([name, env]) => [`  ${name}:`, `    env: ${env}`])];
  return [
    `api_url: ${JSON.stringify(input.apiUrl)}`,
    `identity_id: ${input.id ?? identityId}`,
    `key_file: ${JSON.stringify(input.keyFile)}`,
    ...secretLines,
    '',
  ].join('\n');
}

/** The private half of the generated enrolment key. */
export function privateKeyOf(key: GeneratedKey): KeyObject {
  return createPrivateKey(key.pem);
}

export interface AgentDouble {
  readonly clock: FakeClock;
  readonly log: LogSink;
  readonly key: GeneratedKey;
  readonly scratch: ScratchDirectory;
  readonly api: FakeApi;
  /** Writes a PEM with mode 0600 and answers its path. */
  keyFile(name?: string, pem?: string): Promise<string>;
  /** Writes the configuration for the running double and returns its path. */
  writeConfig(name?: string, input?: Partial<Omit<ConfigInput, 'apiUrl'>>): Promise<string>;
  /** The options `runAgent` takes, against the double and the fake clock. */
  agentOptions(
    runner: JobRunner,
    stop: AbortSignal,
    configPath: string,
    env?: NodeJS.ProcessEnv,
  ): Promise<AgentOptions>;
}

/**
 * One fake-clock world per test: the double is open in `beforeEach`, closed and checked for contract
 * violations in `afterEach`.
 */
export interface DoubleSettings {
  readonly leaseMs?: number;
  readonly heartbeatMs?: number;
}

interface Running {
  clock?: FakeClock | undefined;
  sink?: LogSink | undefined;
  key?: GeneratedKey | undefined;
  api?: FakeApi | undefined;
}

async function openRunning(settings: DoubleSettings): Promise<Running> {
  const clock = createFakeClock();
  const key = ecKey('P-256');
  const api = await openDouble({
    identityId,
    publicKey: key.publicKey,
    clock,
    ...(settings.leaseMs === undefined ? {} : { leaseMs: settings.leaseMs }),
    ...(settings.heartbeatMs === undefined ? {} : { heartbeatMs: settings.heartbeatMs }),
  });
  clock.setBusy(() => api.busy());
  return { clock, sink: createLogSink(() => clock.wall()), key, api };
}

async function closeRunning(running: Running): Promise<void> {
  const closing = running.api;
  running.api = undefined;
  running.clock?.dispose();
  running.clock = undefined;
  running.sink = undefined;
  running.key = undefined;
  await closing?.close();
}

export function useAgentDouble(settings: DoubleSettings = {}): AgentDouble {
  const scratch = useScratchDirectory();
  const running: Running = {};
  beforeEach(async () => {
    Object.assign(running, await openRunning(settings));
  });
  afterEach(async () => {
    await closeRunning(running);
  });
  return worldOf(scratch, running);
}

function present<T>(value: T | undefined, what: string): T {
  if (value === undefined) {
    throw new Error(`the ${what} is only available inside a test`);
  }
  return value;
}

function worldOf(scratch: ScratchDirectory, running: Running): AgentDouble {
  const keyFile = async (
    name = 'enrolment-key.pem',
    pem = present(running.key, 'key').pem,
  ): Promise<string> => scratch.write(name, pem);
  const writeConfig = async (
    name = 'evidgate-agent.yaml',
    input: Partial<Omit<ConfigInput, 'apiUrl'>> = {},
  ): Promise<string> => {
    const keyPath = await keyFile();
    const text = configYaml({
      apiUrl: present(running.api, 'double').url,
      keyFile: keyPath,
      ...input,
    });
    return scratch.write(name, text);
  };
  const agentOptions = async (
    runner: JobRunner,
    stop: AbortSignal,
    configPath: string,
    env: NodeJS.ProcessEnv = {},
  ): Promise<AgentOptions> => {
    const config: AgentConfig = await loadConfig(configPath);
    return {
      config,
      runner,
      env,
      log: present(running.sink, 'log').log,
      stop,
      clock: present(running.clock, 'clock'),
      fetch: present(running.api, 'double').fetch,
    };
  };
  return {
    scratch,
    get clock(): FakeClock {
      return present(running.clock, 'clock');
    },
    get log(): LogSink {
      return present(running.sink, 'log');
    },
    get key(): GeneratedKey {
      return present(running.key, 'key');
    },
    get api(): FakeApi {
      return present(running.api, 'double');
    },
    keyFile,
    writeConfig,
    agentOptions,
  };
}

export interface Deferred {
  readonly promise: Promise<void>;
  resolve(): void;
}

export function deferred(): Deferred {
  let resolver: (() => void) | undefined;
  const promise = new Promise<void>((resolve) => {
    resolver = resolve;
  });
  return {
    promise,
    resolve: () => {
      resolver?.();
    },
  };
}

export interface HeldRunner {
  readonly runner: JobRunner;
  started(): boolean;
  aborted(): boolean;
  /** The fake wall time when the runner first saw its signal abort. */
  abortWall(): number | undefined;
  calls(): number;
  /** Lets the runner finish as if its work was done. */
  finish(): void;
}

/** A runner that reports its start and its abort; it ends on abort unless told not to honour it. */
export function heldRunner(
  clock: Clock,
  options: { readonly honourAbort?: boolean } = {},
): HeldRunner {
  const release = deferred();
  let started = false;
  let calls = 0;
  let sawAbort = false;
  let wall: number | undefined;
  const runner: JobRunner = async (job) => {
    calls += 1;
    started = true;
    const aborted = new Promise<void>((resolve) => {
      if (job.signal.aborted) {
        resolve();
      } else {
        job.signal.addEventListener('abort', () => resolve(), { once: true });
      }
    });
    const mark = (): void => {
      sawAbort = true;
      wall = clock.wall();
    };
    if (job.signal.aborted) {
      mark();
    } else {
      job.signal.addEventListener('abort', mark, { once: true });
    }
    if (options.honourAbort === false) {
      await release.promise;
      return;
    }
    await Promise.race([aborted, release.promise]);
  };
  return {
    runner,
    started: () => started,
    aborted: () => sawAbort,
    abortWall: () => wall,
    calls: () => calls,
    finish: () => {
      release.resolve();
    },
  };
}

/** Waits in real time until `predicate` holds; virtual time does not move without a sleeper. */
export async function eventually(
  predicate: () => boolean,
  what: string,
  timeoutMs = 2_000,
): Promise<void> {
  const deadline = performance.now() + timeoutMs;
  while (!predicate()) {
    if (performance.now() > deadline) {
      throw new Error(`timed out waiting for ${what}`);
    }
    await delay(2);
  }
}
