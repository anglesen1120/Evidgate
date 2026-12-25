// Runs a checked job: refuses what needs no container to be refused, then checks out, installs and
// tests in three containers that share only the workspace, and removes everything it made.
import { readFileBounded } from '@evidgate/cli/shared';

import type { Clock } from '../clock.js';
import type { JobPlan } from '../jobspec.js';
import type { Log } from '../log.js';
import { resolveSecrets, type SecretHost, type SecretValue } from '../secrets.js';

import { containersRemain, removeLabelled } from './cleanup.js';
import { jobLabels, jobNames, type ContainerSpec, type Mount } from './containerArgs.js';
import { pinEndpoints, type HostLookup, type PinnedEndpoint } from './egress.js';
import { secretEnvironment } from './environment.js';
import { JobStop } from './jobStop.js';
import type { CgroupRoots } from './limits.js';
import { createNetworks, startProxy, type ProxyHost } from './proxy.js';
import { runStep } from './stepRun.js';
import { jobSteps, stepResult, type JobParts, type Step } from './steps.js';
import { repositoryUrl } from './repositoryUrl.js';
import type {
  ContainerRuntime,
  EngineResult,
  EngineRunInput,
  EngineRunner,
  RepositoryEntry,
  SandboxConfig,
  SetupPhase,
} from './types.js';
import { measureTrees } from './tree.js';
import { untilAborted } from './untilAborted.js';

export interface EngineHost {
  readonly config: SandboxConfig;
  readonly agentId: string;
  /** Where the repository's token comes from. */
  readonly secrets: SecretHost;
  readonly runtime: ContainerRuntime;
  readonly clock: Clock;
  readonly log: Log;
  readonly uid: number;
  readonly gid: number;
  /** The agent's own Evidgate reporter, mounted into the test step. */
  readonly reporter: readonly Mount[];
  /** How long a container may take to end after TERM. */
  readonly graceMs: number;
  readonly lookup?: HostLookup;
  readonly roots?: CgroupRoots;
}

const maxCaBytes = 64 * 1024;

export function createEngineRunner(host: EngineHost): EngineRunner {
  const unremoved: UnremovedJobs = new Map();
  return { run: (input) => runJob(host, input, unremoved) };
}

/** Jobs whose containers or networks would not go, with the labels that find them. */
type UnremovedJobs = Map<string, readonly string[]>;

/** Nothing new runs beside what an earlier job left: each is tried again first. */
async function removeEarlier(host: EngineHost, unremoved: UnremovedJobs): Promise<boolean> {
  for (const [jobId, labels] of unremoved) {
    if (!(await removeLabelled(host.runtime, labels, host.clock))) {
      return false;
    }
    unremoved.delete(jobId);
  }
  return true;
}

type Failure = Extract<EngineResult, { kind: 'setup_failed' }>;

function failed(phase: SetupPhase, code: string): Failure {
  return { kind: 'setup_failed', phase, code };
}

async function runJob(
  host: EngineHost,
  input: EngineRunInput,
  unremoved: UnremovedJobs,
): Promise<EngineResult> {
  const stop = new JobStop(host.clock, input.signal);
  stop.after(input.executionLimitMs ?? input.plan.executionTimeoutS * 1000, 'execution_time');
  try {
    const cleared = await untilAborted(removeEarlier(host, unremoved), stop.signal);
    if (stop.reason !== undefined) {
      return stop.reason;
    }
    const prepared =
      cleared === true
        ? await prepare(host, input)
        : failed('workspace', 'earlier_job_not_removed');
    if ('kind' in prepared) {
      host.log('sandbox_refused', { job_id: input.workspace.jobId, code: prepared.code });
      return prepared;
    }
    return await runPrepared(host, input, { prepared, stop, unremoved });
  } finally {
    stop.close();
  }
}

interface PreparedRun {
  readonly prepared: Prepared;
  readonly stop: JobStop;
  readonly unremoved: UnremovedJobs;
}

/** Runs the steps and removes whatever they made, however they end. */
async function runPrepared(
  host: EngineHost,
  input: EngineRunInput,
  { prepared, stop, unremoved }: PreparedRun,
): Promise<EngineResult> {
  const jobId = input.workspace.jobId;
  const labels = jobLabels(host.agentId, jobId);
  try {
    const result = stop.reason ?? (await runSteps(host, input, prepared, stop, labels));
    if (result.kind === 'setup_failed') {
      host.log('sandbox_setup_failed', { job_id: jobId, code: result.code });
    }
    return result;
  } finally {
    if (!(await removeLabelled(host.runtime, labels, host.clock))) {
      // Tried again before the next job, and on the next start by the agent's label.
      unremoved.set(jobId, labels);
      // A leftover network cannot write the workspace; only a container makes it unsafe to read.
      if (await containersRemain(host.runtime, labels)) {
        input.workspace.abandon();
      }
      host.log('sandbox_resources_left', { job_id: jobId });
    }
  }
}

interface Prepared {
  readonly parts: JobParts;
  readonly image: string;
}

/** Everything that can be refused before the runtime is asked for anything. */
async function prepare(host: EngineHost, input: EngineRunInput): Promise<Prepared | Failure> {
  const { plan } = input;
  const repository = host.config.repositories.get(repositoryUrl(plan.repo));
  if (repository === undefined) {
    return failed('repository', 'repository_not_listed');
  }
  const imageName = host.config.engines.get(plan.engine.family);
  if (imageName === undefined) {
    return failed('image', 'engine_not_configured');
  }
  const environment = secretEnvironment(input.secrets);
  if (!environment.ok) {
    return failed('test', environment.code);
  }
  const credential = await repositoryCredential(host, repository);
  if (credential === 'unavailable') {
    return failed('repository', 'credential_unavailable');
  }
  if (await namesAToken(host, input.secrets)) {
    return failed('repository', 'credential_named_by_job');
  }
  const repositoryCa = await readCa(repository.caFile);
  const registryCa = await readCa(host.config.registry.caFile);
  if (repositoryCa === 'unreadable' || registryCa === 'unreadable') {
    return failed('repository', 'ca_unreadable');
  }
  return {
    image: `${imageName}@${plan.engine.imageDigest}`,
    parts: {
      plan,
      producerId: input.producerId,
      repository,
      ...(repositoryCa === undefined ? {} : { repositoryCa }),
      registry: host.config.registry,
      ...(registryCa === undefined ? {} : { registryCa }),
      ...(credential === undefined ? {} : { credential }),
      secrets: environment.values,
      egress: host.config.egress,
      workspace: input.workspace.directory,
      spool: input.spoolDirectory,
      reporter: host.reporter,
    },
  };
}

async function repositoryCredential(
  host: EngineHost,
  repository: RepositoryEntry,
): Promise<SecretValue | 'unavailable' | undefined> {
  if (repository.secret === undefined) {
    return undefined;
  }
  const resolved = await resolveSecrets([`secret:${repository.secret}`], host.secrets);
  return (resolved.ok ? resolved.values.values().next().value : undefined) ?? 'unavailable';
}

/** No repository's token, this one's or another's, may reach the test step, under any name. */
async function namesAToken(
  host: EngineHost,
  secrets: ReadonlyMap<string, SecretValue>,
): Promise<boolean> {
  const values = new Set([...secrets.values()].map((value) => value.reveal()));
  for (const repository of host.config.repositories.values()) {
    if (repository.secret !== undefined && secrets.has(`secret:${repository.secret}`)) {
      return true;
    }
    const token = await repositoryCredential(host, repository);
    if (token !== undefined && token !== 'unavailable' && values.has(token.reveal())) {
      return true;
    }
  }
  return false;
}

async function readCa(path: string | undefined): Promise<string | undefined> {
  if (path === undefined) {
    return undefined;
  }
  const read = await readFileBounded(path, maxCaBytes);
  return read.ok ? new TextDecoder().decode(read.bytes) : 'unreadable';
}

/** What the job has used up so far of the budgets that span its steps. */
interface Spent {
  cpuUsec: number;
  wallMs: number;
}

async function runSteps(
  host: EngineHost,
  input: EngineRunInput,
  prepared: Prepared,
  stop: JobStop,
  labels: readonly string[],
): Promise<EngineResult> {
  const jobId = input.workspace.jobId;
  const proxy: ProxyHost = {
    runtime: host.runtime,
    clock: host.clock,
    image: host.config.proxyImage,
    uid: host.uid,
    gid: host.gid,
    jobId,
    labels,
  };
  for (const image of [prepared.image, host.config.proxyImage]) {
    if (!(await ensureImage(host, image, stop))) {
      return stop.reason ?? failed('image', 'image_unavailable');
    }
  }
  if (!(await createNetworks(proxy))) {
    return stop.reason ?? failed('network', 'network_failed');
  }
  const spent: Spent = { cpuUsec: 0, wallMs: 0 };
  for (const step of jobSteps(prepared.parts)) {
    const result = await runOne(host, input, { step, image: prepared.image, proxy, stop, spent });
    if (result !== undefined) {
      return result;
    }
  }
  // Every step list ends with the test, which always has a result.
  return failed('test', 'step_failed');
}

/** Present, or pulled by digest. A pull is ended by the job's stop. */
async function ensureImage(host: EngineHost, image: string, stop: JobStop): Promise<boolean> {
  const present = await host.runtime.run(['image', 'inspect', '--format', '{{.Id}}', image], {
    signal: stop.signal,
    discardOutput: true,
  });
  if (present.code === 0) {
    return true;
  }
  if (stop.reason !== undefined) {
    return false;
  }
  const pulled = await host.runtime.run(['pull', '--quiet', image], {
    signal: stop.signal,
    discardOutput: true,
  });
  return pulled.code === 0 && stop.reason === undefined;
}

interface StepContext {
  readonly step: Step;
  readonly image: string;
  readonly proxy: ProxyHost;
  readonly stop: JobStop;
  readonly spent: Spent;
}

/** A step behind its own proxy. `undefined` lets the next step run. */
async function runOne(
  host: EngineHost,
  input: EngineRunInput,
  context: StepContext,
): Promise<EngineResult | undefined> {
  const { step, proxy, stop, spent } = context;
  const { plan, workspace } = input;
  const names = jobNames(workspace.jobId);
  const allow = await pinned(host, workspace.jobId, step, stop.signal);
  if (allow === undefined) {
    return stop.reason ?? failed('network', 'address_refused');
  }
  const wallMs = plan.limits.wallClockS * 1000 - spent.wallMs;
  const cpuUsec =
    plan.limits.cpuMs === undefined ? undefined : plan.limits.cpuMs * 1000 - spent.cpuUsec;
  if (wallMs <= 0 || (cpuUsec !== undefined && cpuUsec <= 0)) {
    stop.breach(wallMs <= 0 ? 'wall_clock' : 'cpu_time');
  }
  if (stop.reason !== undefined) {
    return stop.reason;
  }
  const proxyName = names.container(`proxy-${step.name}`);
  if (!(await startProxy(proxy, proxyName, allow, stop.signal))) {
    return stop.reason ?? failed('network', 'proxy_failed');
  }
  const outcome = await runStep({
    runtime: host.runtime,
    clock: host.clock,
    stop,
    spec: containerSpec(host, context, workspace.jobId, plan),
    step,
    limits: {
      wallMs,
      ...(cpuUsec === undefined ? {} : { cpuUsec }),
      workspaceBytes: host.config.limits.workspaceMb * 1024 * 1024,
      graceMs: host.graceMs,
    },
    measureWorkspace: (signal) => measureTrees([workspace.directory, input.spoolDirectory], signal),
    ...(host.roots === undefined ? {} : { roots: host.roots }),
  });
  spent.wallMs += outcome.wallMs;
  spent.cpuUsec += outcome.cpuUsec;
  const removed = await host.runtime.run(['rm', '-f', '-v', proxyName], { discardOutput: true });
  if (stop.reason !== undefined) {
    return stop.reason;
  }
  const result = stepResult(step.name, outcome.exitCode ?? -1, outcome.output, plan.engine.version);
  // A proxy left behind answers to the same name as the next step's, with its own allow list.
  return result ?? (removed.code === 0 ? undefined : failed('network', 'proxy_not_removed'));
}

/**
 * The step's allow list at checked addresses. A host the step cannot do without refuses the step;
 * any other refused host is only left out.
 */
async function pinned(
  host: EngineHost,
  jobId: string,
  step: Step,
  signal: AbortSignal,
): Promise<readonly PinnedEndpoint[] | undefined> {
  const { allowed, refused } = await pinEndpoints(step.egress, { lookup: host.lookup, signal });
  if (refused.length > 0) {
    host.log('sandbox_egress_refused', { job_id: jobId, code: step.name });
  }
  return refused.some((entry) => step.required.includes(entry)) ? undefined : allowed;
}

function containerSpec(
  host: EngineHost,
  { step, image }: StepContext,
  jobId: string,
  plan: JobPlan,
): ContainerSpec {
  const names = jobNames(jobId);
  return {
    name: names.container(step.name),
    image,
    labels: jobLabels(host.agentId, jobId),
    uid: host.uid,
    gid: host.gid,
    network: names.internalNetwork,
    environment: step.environment,
    mounts: step.mounts,
    workdir: '/',
    memoryMb: Math.min(plan.limits.memoryMb, host.config.limits.memoryMb),
    cpus: host.config.limits.cpus,
    pids: host.config.limits.pids,
    tmpMb: 1024,
    ...(step.shmMb === undefined ? {} : { shmMb: step.shmMb }),
    maxFileMb: host.config.limits.workspaceMb,
    command: step.command,
  };
}
