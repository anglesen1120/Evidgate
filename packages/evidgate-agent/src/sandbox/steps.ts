// What each of the three containers of a job runs, what it is given and whom it may reach, and what
// its exit code means.
import type { JobPlan } from '../jobspec.js';
import type { SecretValue } from '../secrets.js';

import type { Mount } from './containerArgs.js';
import { proxyEnvironment } from './environment.js';
import { checkoutScript, exitCodes, installScript, testScript } from './scripts.js';
import type {
  Endpoint,
  EngineResult,
  RegistryEntry,
  RepositoryEntry,
  SetupPhase,
} from './types.js';

export type StepName = 'checkout' | 'install' | 'test';

export interface Step {
  readonly name: StepName;
  readonly command: readonly [string, ...string[]];
  readonly environment: Readonly<Record<string, string>>;
  /** One line for standard input, where the credentials go: never an argument or a variable. */
  readonly input: string;
  readonly mounts: readonly Mount[];
  /** The hosts the step's proxy allows. */
  readonly egress: readonly Endpoint[];
  /** The hosts without which the step cannot work at all. */
  readonly required: readonly Endpoint[];
  readonly shmMb?: number;
}

export interface JobParts {
  readonly plan: JobPlan;
  readonly repository: RepositoryEntry;
  readonly repositoryCa?: string;
  readonly registry: RegistryEntry;
  readonly registryCa?: string;
  /** The repository's token, when its entry names one. */
  readonly credential?: SecretValue;
  /** By variable name; only the test step gets them. */
  readonly secrets: ReadonlyMap<string, SecretValue>;
  readonly egress: readonly Endpoint[];
  readonly workspace: string;
  readonly spool: string;
  readonly reporter: readonly Mount[];
}

const workspaceTarget = '/workspace';
const checkoutTarget = `${workspaceTarget}/checkout`;
const spoolTarget = '/spool';

export function jobSteps(job: JobParts): readonly Step[] {
  const directories = installDirectories(job.plan);
  return [
    checkoutStep(job),
    ...(directories.length === 0 ? [] : [installStep(job, directories)]),
    testStep(job, directories[0] ?? '.'),
  ];
}

function installDirectories(plan: JobPlan): readonly string[] {
  const named = plan.operations.flatMap((operation) =>
    operation.stage === 'prepare' ? [operation.directory ?? '.'] : [],
  );
  return [...new Set(named)];
}

/** One invocation for all of them; an empty list asks for the whole suite. */
function selectors(plan: JobPlan): readonly string[] {
  const lists = plan.operations.flatMap((operation) =>
    operation.stage === 'execute' ? [operation.selectors] : [],
  );
  return lists.some((list) => list.length === 0) ? [] : [...new Set(lists.flat())];
}

function baseEnvironment(
  extra: Readonly<Record<string, string>>,
): Readonly<Record<string, string>> {
  return { HOME: '/tmp', ...proxyEnvironment(), ...extra };
}

function workspaceMount(job: JobParts): Mount {
  return { source: job.workspace, target: workspaceTarget, readOnly: false };
}

function checkoutStep(job: JobParts): Step {
  const { plan, repository, credential } = job;
  const basic =
    credential === undefined
      ? ''
      : Buffer.from(`${repository.username}:${credential.reveal()}`).toString('base64');
  return {
    name: 'checkout',
    command: ['sh', '-c', checkoutScript, 'checkout', plan.repo, plan.commit, plan.engine.version],
    environment: baseEnvironment(
      job.repositoryCa === undefined ? {} : { GIT_CA_PEM: job.repositoryCa },
    ),
    input: `${basic}\n`,
    mounts: [workspaceMount(job)],
    egress: [repository],
    required: [repository],
  };
}

function installStep(job: JobParts, directories: readonly string[]): Step {
  const tests = directories[0] ?? '.';
  return {
    name: 'install',
    command: ['sh', '-c', installScript, 'install', job.plan.engine.version, tests, ...directories],
    environment: baseEnvironment({
      npm_config_cache: `${workspaceTarget}/npm-cache`,
      npm_config_update_notifier: 'false',
      REGISTRY_URL: job.registry.url,
      ...(job.registryCa === undefined ? {} : { REGISTRY_CA_PEM: job.registryCa }),
    }),
    input: '',
    mounts: [workspaceMount(job)],
    egress: [job.registry, ...job.egress],
    required: [job.registry],
  };
}

function testStep(job: JobParts, directory: string): Step {
  const modules = [directory, '.'].map((path) => `${checkoutTarget}/${path}/node_modules`);
  const secrets = Object.fromEntries(
    [...job.secrets].map(([name, value]) => [name, value.reveal()]),
  );
  return {
    name: 'test',
    command: [
      'node',
      '--input-type=module',
      '-e',
      testScript,
      '--',
      `${checkoutTarget}/${directory}`,
      ...selectors(job.plan),
    ],
    environment: baseEnvironment({
      CI: '1',
      NODE_PATH: modules.join(':'),
      EVIDGATE_SPOOL_DIR: spoolTarget,
      EVIDGATE_RUN_ID: runId(job.plan.runNamespace),
    }),
    input: `${JSON.stringify(secrets)}\n`,
    mounts: [
      workspaceMount(job),
      { source: job.spool, target: spoolTarget, readOnly: false },
      ...job.reporter,
    ],
    egress: job.egress,
    required: [],
    shmMb: 1024,
  };
}

/** The run id the namespace `run-<32 hex>` stands for. */
function runId(namespace: string): string {
  const hex = namespace.slice('run-'.length);
  return [
    hex.slice(0, 8),
    hex.slice(8, 12),
    hex.slice(12, 16),
    hex.slice(16, 20),
    hex.slice(20),
  ].join('-');
}

const failures: ReadonlyMap<number, readonly [SetupPhase, string]> = new Map([
  [exitCodes.engineMismatch, ['engine', 'engine_version_mismatch']],
  [exitCodes.fetchFailed, ['checkout', 'fetch_failed']],
  [exitCodes.checkoutFailed, ['checkout', 'checkout_failed']],
  [exitCodes.commitMismatch, ['checkout', 'commit_mismatch']],
  [exitCodes.directoryMissing, ['install', 'directory_missing']],
  [exitCodes.lockFileMissing, ['install', 'lock_file_missing']],
  [exitCodes.installFailed, ['install', 'install_failed']],
  [exitCodes.playwrightMissing, ['install', 'playwright_missing']],
  [exitCodes.playwrightMismatch, ['engine', 'engine_version_mismatch']],
]);

// The found version comes out of the job's own container, so only something shaped like one is kept.
const versionShape = /^[0-9A-Za-z.+-]{1,64}$/;

/** What an exit code of a step means; `undefined` when the next step may run. */
export function stepResult(
  step: StepName,
  exitCode: number,
  output: string,
  expectedVersion: string,
): EngineResult | undefined {
  if (step === 'test') {
    return exitCode === exitCodes.playwrightMissing
      ? { kind: 'setup_failed', phase: 'test', code: 'playwright_missing' }
      : { kind: 'finished', exitCode };
  }
  if (exitCode === 0) {
    return undefined;
  }
  const [phase, code] = failures.get(exitCode) ?? [step, 'step_failed'];
  if (code !== 'engine_version_mismatch') {
    return { kind: 'setup_failed', phase, code };
  }
  const found = versionShape.test(output) ? output : 'unreadable';
  return {
    kind: 'setup_failed',
    phase,
    code,
    versions: { expected: expectedVersion, found },
  };
}
