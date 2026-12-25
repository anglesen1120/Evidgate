// The sandbox of one agent: what its host must offer before it may run anything, the removal of what
// an earlier crash left, and one job's run with its workspace.
import { stat } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError, errnoName } from '@evidgate/cli/shared';

import type { Clock } from '../clock.js';
import type { JobPlan } from '../jobspec.js';
import type { Log } from '../log.js';
import type { SecretHost, SecretValue } from '../secrets.js';

import { removeLabelled } from './cleanup.js';
import { agentLabel, type Mount } from './containerArgs.js';
import type { HostLookup } from './egress.js';
import { createEngineRunner } from './engineRunner.js';
import { reporterMounts } from './reporterMounts.js';
import { commandLineRuntime } from './runtime.js';
import type {
  ContainerRuntime,
  EngineResult,
  EngineRunner,
  JobDirectories,
  RunFinished,
  SandboxConfig,
} from './types.js';
import { checkWorkspaceRoot, openWorkspaces, type Workspaces } from './workspace.js';

const queryTimeoutMs = 30_000;
// The first engine version whose internal networks can leave the host without an address on them.
const minimumDockerMajor = 28;
// Well inside the time the agent gives a job to stop.
const containerGraceMs = 3000;

export interface HostFacts {
  readonly platform: NodeJS.Platform;
  readonly uid: number | undefined;
  readonly gid: number | undefined;
  readonly env: NodeJS.ProcessEnv;
  /** Where the host's cgroup tree is mounted. */
  readonly cgroupRoot?: string;
}

export function hostFacts(env: NodeJS.ProcessEnv): HostFacts {
  return { platform: process.platform, uid: process.getuid?.(), gid: process.getgid?.(), env };
}

export interface Preflight {
  readonly uid: number;
  readonly gid: number;
  readonly reporter: readonly Mount[];
}

function refused(problem: string, code: string): CliError {
  return new CliError(problem, { code });
}

/** Throws with the reason when this host cannot run a job inside the limits the sandbox promises. */
export async function preflightSandbox(
  config: SandboxConfig,
  facts: HostFacts,
  runtime: ContainerRuntime = commandLineRuntime(config.runtime, facts.env),
): Promise<Preflight> {
  const { uid, gid } = facts;
  if (facts.platform !== 'linux' || uid === undefined || gid === undefined) {
    throw refused('jobs run only on Linux', 'sandbox_platform_unsupported');
  }
  if (uid === 0 || gid === 0) {
    throw refused('the agent must not run as root or in the root group', 'sandbox_root_user');
  }
  if (config.runtime !== 'docker') {
    throw refused('only docker is proven to hold the sandbox', 'sandbox_runtime_unproven');
  }
  await checkCgroups(facts.cgroupRoot ?? '/sys/fs/cgroup');
  await checkDaemon(runtime, facts.env);
  await checkWorkspaceRoot(config.workspaceRoot, uid);
  let reporter: readonly Mount[];
  try {
    reporter = await reporterMounts();
  } catch {
    throw refused('the Evidgate reporter is not installed beside the agent', 'sandbox_reporter');
  }
  return { uid, gid, reporter };
}

async function checkCgroups(root: string): Promise<void> {
  try {
    await stat(join(root, 'cgroup.controllers'));
  } catch {
    throw refused('the host must use cgroup v2 alone', 'sandbox_cgroup_unsupported');
  }
}

async function checkDaemon(runtime: ContainerRuntime, env: NodeJS.ProcessEnv): Promise<void> {
  const ask = async (args: readonly string[]): Promise<string> => {
    const result = await runtime.run(args, { timeoutMs: queryTimeoutMs });
    if (result.code !== 0) {
      throw refused('docker does not answer', 'sandbox_runtime_unavailable');
    }
    return result.stdout.trim();
  };
  const version = await ask(['version', '--format', '{{.Server.Version}}']);
  if (!(Number.parseInt(version, 10) >= minimumDockerMajor)) {
    throw refused(
      `docker ${String(minimumDockerMajor)} or newer is needed`,
      'sandbox_runtime_too_old',
    );
  }
  if ((await ask(['info', '--format', '{{.CgroupVersion}}'])) !== '2') {
    throw refused('docker must use cgroup v2', 'sandbox_cgroup_unsupported');
  }
  // The limit watch reads this host's process table, and the workspace is mounted by path.
  const endpoint =
    env['DOCKER_HOST'] ??
    (await ask(['context', 'inspect', '--format', '{{.Endpoints.docker.Host}}']));
  if (!endpoint.startsWith('unix://')) {
    throw refused('docker must run on this host', 'sandbox_runtime_remote');
  }
}

export interface SandboxOptions {
  readonly config: SandboxConfig;
  readonly agentId: string;
  readonly secrets: SecretHost;
  readonly facts: HostFacts;
  readonly clock: Clock;
  readonly log: Log;
  /** How host names become the addresses the proxy is pinned to; the system resolver by default. */
  readonly lookup?: HostLookup;
}

export interface SandboxJob {
  /** A lower-case UUID; names the workspace, the containers and the networks. */
  readonly jobId: string;
  readonly plan: JobPlan;
  readonly producerId: string;
  readonly secrets: ReadonlyMap<string, SecretValue>;
  readonly spoolDirectory: string;
  readonly signal: AbortSignal;
  readonly executionLimitMs?: number;
  /** A container of the job could not be removed; said before `afterRun` is called. */
  readonly onContainersLeft?: () => void;
}

export interface Sandbox {
  /** Opens the job's raw spool and outbound directories, both empty. */
  directories(jobId: string): Promise<JobDirectories>;
  /**
   * Runs the job in a workspace of its own, which is gone when this resolves. `afterRun` is called
   * once the job's containers are gone and before the workspace is disposed, also when it aborts.
   */
  run(job: SandboxJob, afterRun?: (finished: RunFinished) => Promise<void>): Promise<EngineResult>;
  /** Lets go of the workspace root. */
  close(): Promise<void>;
}

/** Refuses an unfit host, takes the workspace root and removes what an earlier crash left. */
export async function startSandbox(options: SandboxOptions): Promise<Sandbox> {
  const { config, agentId, facts, clock, log } = options;
  const runtime = commandLineRuntime(config.runtime, facts.env);
  const { uid, gid, reporter } = await preflightSandbox(config, facts, runtime);
  // The root's lock comes first: a second agent process must not remove the first one's containers.
  const workspaces = await openWorkspaces({ root: config.workspaceRoot, uid, log });
  try {
    if (!(await removeLabelled(runtime, [`${agentLabel}=${agentId}`], clock))) {
      throw refused('containers of an earlier run cannot be removed', 'sandbox_leftovers');
    }
    await workspaces.removeLeftovers();
  } catch (error) {
    await workspaces.close();
    throw error;
  }
  const engine = createEngineRunner({
    config,
    agentId,
    secrets: options.secrets,
    runtime,
    clock,
    log,
    uid,
    gid,
    reporter,
    graceMs: containerGraceMs,
    ...(options.lookup === undefined ? {} : { lookup: options.lookup }),
  });
  return {
    directories: (jobId) => workspaces.openJob(jobId),
    run: (job, afterRun) => runInWorkspace(engine, workspaces, job, log, afterRun),
    close: () => workspaces.close(),
  };
}

export async function runInWorkspace(
  engine: EngineRunner,
  workspaces: Workspaces,
  job: SandboxJob,
  log: Log,
  afterRun?: (finished: RunFinished) => Promise<void>,
): Promise<EngineResult> {
  let workspace;
  try {
    workspace = await workspaces.create(job.jobId);
  } catch (error) {
    const code = error instanceof CliError ? error.code : errnoName(error);
    log('sandbox_setup_failed', { job_id: job.jobId, code });
    return { kind: 'setup_failed', phase: 'workspace', code: 'workspace_failed' };
  }
  let result: EngineResult | undefined;
  try {
    result = await engine.run({
      plan: job.plan,
      producerId: job.producerId,
      workspace: {
        ...workspace,
        abandon: () => {
          workspace.abandon();
          job.onContainersLeft?.();
        },
      },
      secrets: job.secrets,
      spoolDirectory: job.spoolDirectory,
      signal: job.signal,
      ...(job.executionLimitMs === undefined ? {} : { executionLimitMs: job.executionLimitMs }),
    });
  } finally {
    try {
      if (result !== undefined && afterRun !== undefined) {
        await afterRun({ workspaceDirectory: workspace.directory, result });
      }
    } finally {
      await workspace.dispose();
    }
  }
  return result;
}
