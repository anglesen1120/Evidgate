// The pieces of a sandbox job for the engine specs: a plan, a config listed for its repository, a
// secret host, a workspace and an assembled engine host around the fake runtime.
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from '@evidgate/cli/shared';

import type { Clock } from '../clock.js';
import type { JobPlan } from '../jobspec.js';
import type { LogFields } from '../log.js';
import { SecretValue, type SecretHost } from '../secrets.js';

import { createEngineRunner, type EngineHost } from './engineRunner.js';
import { createFakeDocker, type FakeDocker, writeCgroupTree } from './fakeDocker.testing.js';
import type {
  EngineResult,
  EngineRunInput,
  Endpoint,
  RepositoryEntry,
  SandboxConfig,
  Workspace,
} from './types.js';
import type { CgroupRoots } from './limits.js';

export const jobId = '018f0000-0000-7000-8000-00000000a9e1';
export const agentId = '0192f0c1-0000-7000-8000-0000000000a1';
export const repoUrl = 'https://git.example.com/acme/app';
export const repoHost = 'git.example.com';
export const registryUrl = 'https://registry.example.com';
export const registryHost = 'registry.example.com';
export const appHost = 'cdn.example.com';
export const repoToken = 'git-token-value-0123456789';
export const jobSecret = 'api-secret-value-9876543210';
export const commit = '0123456789abcdef0123456789abcdef01234567';
export const digest = 'sha256:abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789';

export interface RecordedLog {
  readonly event: string;
  readonly fields: LogFields | undefined;
}

export function repositoryEntry(overrides: Partial<RepositoryEntry> = {}): RepositoryEntry {
  return {
    url: repoUrl,
    host: repoHost,
    port: 443,
    private: false,
    username: 'x-access-token',
    secret: 'git-token',
    ...overrides,
  };
}

/** The same entry without a configured secret. */
export function repositoryWithoutSecret(entry: RepositoryEntry): RepositoryEntry {
  return {
    url: entry.url,
    host: entry.host,
    port: entry.port,
    private: entry.private,
    username: entry.username,
  };
}

export function endpoint(overrides: Partial<Endpoint> & { host: string }): Endpoint {
  return { port: 443, private: false, ...overrides };
}

export function sandboxConfig(overrides: Partial<SandboxConfig> = {}): SandboxConfig {
  return {
    runtime: 'docker',
    workspaceRoot: '/srv/evidgate/workspaces',
    proxyImage: `ghcr.io/evidgate/proxy@${digest}`,
    engines: new Map([['playwright', 'mcr.microsoft.com/playwright']]),
    repositories: new Map([[repoUrl, repositoryEntry()]]),
    registry: { url: registryUrl, host: registryHost, port: 443, private: false },
    egress: [endpoint({ host: appHost })],
    limits: { pids: 512, workspaceMb: 2048, cpus: 2, memoryMb: 4096 },
    ...overrides,
  };
}

export function jobPlan(overrides: Partial<JobPlan> = {}): JobPlan {
  return {
    runNamespace: 'run-0123456789abcdef0123456789abcdef',
    sideEffecting: false,
    repo: `${repoUrl}/`,
    commit,
    suiteRevisionId: 'suite-rev',
    appDigest: 'sha256:app',
    environmentRevisionId: 'env-rev',
    engine: { family: 'playwright', version: '1.56.1', imageDigest: digest },
    queueTimeoutS: 60,
    executionTimeoutS: 600,
    limits: { memoryMb: 1024, wallClockS: 60, cpuMs: 5000 },
    secretRefs: [],
    artifactPolicy: {
      allowPaths: [],
      maxBytes: 1024,
      kinds: ['raw_report'],
      defaultSensitivity: 'normal',
    },
    operations: [
      { stage: 'prepare', operation: 'install_dependencies' },
      { stage: 'execute', operation: 'run_tests', selectors: ['tests/a.spec.ts'] },
      { stage: 'collect', operation: 'collect_artifacts' },
      { stage: 'cleanup', operation: 'remove_run_data' },
    ],
    ...overrides,
  };
}

/** The agent's resolver for the fixture hosts: one checked public address each. */
export function fixtureLookup(): (host: string) => Promise<readonly string[]> {
  const answers: Record<string, readonly string[]> = {
    [repoHost]: ['93.184.216.34'],
    [registryHost]: ['93.184.216.35'],
    [appHost]: ['93.184.216.36'],
  };
  return (host) =>
    Promise.resolve(answers[host] ?? Promise.reject(new Error(`no fixture answer for ${host}`)));
}

export interface EngineFixture {
  readonly fake: FakeDocker;
  readonly host: EngineHost;
  readonly input: EngineRunInput;
  readonly logs: RecordedLog[];
  readonly repoDirectory: string;
  readonly spoolDirectory: string;
  readonly secrets: ReadonlyMap<string, SecretValue>;
  /** Writes the fake cgroup tree with these counters and uses it for the watch. */
  cgroups(values?: { cpuUsec?: number; pidsRefused?: number; oomKills?: number }): Promise<void>;
  /** Calls the engine with the fixture's input and the given overrides. */
  run(overrides?: Partial<EngineRunInput>): Promise<EngineResult>;
}

export interface FixtureOptions {
  readonly base: string;
  readonly clock: Clock;
  readonly config?: SandboxConfig;
  readonly plan?: JobPlan;
  readonly secrets?: ReadonlyMap<string, SecretValue>;
  readonly host?: Partial<EngineHost>;
}

export async function engineFixture(options: FixtureOptions): Promise<EngineFixture> {
  const { base, clock } = options;
  const fake = createFakeDocker();
  const logs: RecordedLog[] = [];
  const repoDirectory = join(base, 'workspace');
  const spoolDirectory = join(base, 'spool');
  await mkdir(repoDirectory, { recursive: true });
  await mkdir(spoolDirectory, { recursive: true });
  const secrets = options.secrets ?? new Map([['secret:api.token', new SecretValue(jobSecret)]]);
  const secretHost: SecretHost = {
    sources: new Map([['git-token', { env: 'GIT_TOKEN' }]]),
    env: { GIT_TOKEN: repoToken },
    log: () => undefined,
  };
  const workspace: Workspace = {
    jobId,
    directory: repoDirectory,
    abandon: () => undefined,
    dispose: () => Promise.resolve(),
  };
  const config = options.config ?? sandboxConfig();
  const plan = options.plan ?? jobPlan();
  const host: EngineHost = {
    config,
    agentId,
    secrets: secretHost,
    runtime: fake,
    clock,
    log: (event, fields) => {
      logs.push({ event, fields });
    },
    uid: 1000,
    gid: 1000,
    reporter: [
      { source: '/opt/evidgate/reporter', target: '/opt/evidgate/node_modules/r', readOnly: true },
    ],
    graceMs: 3000,
    lookup: fixtureLookup(),
    ...options.host,
  };
  const input: EngineRunInput = {
    plan,
    producerId: 'shard-1',
    workspace,
    secrets,
    spoolDirectory,
    signal: new AbortController().signal,
  };
  let roots: CgroupRoots | undefined;
  return {
    fake,
    host,
    input,
    logs,
    repoDirectory,
    spoolDirectory,
    secrets,
    async cgroups(values) {
      roots = await writeCgroupTree(join(base, 'cgroup-tree'), values);
    },
    run: (overrides) =>
      createEngineRunner(roots === undefined ? host : { ...host, roots }).run({
        ...input,
        ...overrides,
      }),
  };
}

export async function refusalOf(action: Promise<unknown>): Promise<CliError> {
  try {
    await action;
  } catch (error) {
    if (error instanceof CliError) {
      return error;
    }
    throw new Error(`expected a CliError, got ${String(error)}`);
  }
  throw new Error('expected a refusal');
}

/** Writes an unreadable path: a directory where a file is expected. */
export async function unreadableFile(base: string, name: string): Promise<string> {
  const target = join(base, name);
  await mkdir(target, { recursive: true });
  return target;
}

/** Writes a readable PEM file and returns its path. */
export async function pemFile(base: string, name: string): Promise<string> {
  const target = join(base, name);
  await writeFile(target, '-----BEGIN CERTIFICATE-----\nfixture\n-----END CERTIFICATE-----\n');
  return target;
}

/** Every value that follows an occurrence of `flag` in an argument list. */
export function flagValues(args: readonly string[], flag: string): string[] {
  return args.flatMap((arg, index) => (args[index - 1] === flag && arg !== undefined ? [arg] : []));
}

/** The `--env` entries of a create call, by variable name. */
export function envOf(args: readonly string[]): Map<string, string> {
  return new Map(
    flagValues(args, '--env').map((entry) => {
      const at = entry.indexOf('=');
      return at < 0 ? [entry, ''] : [entry.slice(0, at), entry.slice(at + 1)];
    }),
  );
}

/** The names of every container asked for, in order. */
export function createdNames(fake: FakeDocker): string[] {
  return fake.calls
    .filter((args) => args[0] === 'create')
    .map((args) => flagValues(args, '--name')[0] ?? '');
}

/** The containers created for the three steps, in the order they were created (proxies left out). */
export function stepCreates(fake: FakeDocker): (readonly string[])[] {
  return fake.calls.filter((args) => {
    if (args[0] !== 'create') {
      return false;
    }
    const name = flagValues(args, '--name')[0] ?? '';
    return !name.includes('-proxy-');
  });
}

/** The proxy container created for a step. */
export function proxyCreate(fake: FakeDocker, step: string): readonly string[] {
  const found = fake.calls.find(
    (args) =>
      args[0] === 'create' && (flagValues(args, '--name')[0] ?? '').endsWith(`-proxy-${step}`),
  );
  if (found === undefined) {
    throw new Error(`no proxy was created for ${step}`);
  }
  return found;
}

/** The hosts of the proxy's squid rules. */
export function allowedHosts(proxyArgs: readonly string[]): string[] {
  return [
    ...(envOf(proxyArgs).get('SQUID_CONF') ?? '').matchAll(
      /^acl host\d+ dstdom_regex -n -i \^(.*)\$$/gm,
    ),
  ].map((match) => (match[1] ?? '').replace(/\\(.)/g, '$1'));
}
