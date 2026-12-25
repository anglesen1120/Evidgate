// Composition of one claimed job: run its containers, collect inside the sandbox's own window,
// deliver through the shared sender under one lease gate, and keep the outbound copy when delivery
// could not finish. A claimed job that may not run still finalizes its shard through the sender.
import { CliError } from '@evidgate/cli/shared';

import { isRecord, type ClaimedJob } from './claim.js';
import type { Clock } from './clock.js';
import { collectArtifacts } from './collect/collect.js';
import { deliverJob, type JobResult } from './delivery/deliver.js';
import { createLeaseGate, type LeaseGate } from './delivery/gate.js';
import { emptyCollection, type Collection, type DeliveryServer } from './delivery/types.js';
import { runIdOf } from './jobspec.js';
import type { Log } from './log.js';
import type { JobContext, JobEnd, JobRunner, RefusedJob } from './runJob.js';
import type { Sandbox, SandboxJob } from './sandbox/start.js';
import type { EngineResult, JobDirectories, RunFinished } from './sandbox/types.js';
import type { Session } from './session.js';

export interface JobRunnerOptions {
  readonly sandbox: Sandbox;
  readonly apiUrl: string;
  readonly session: Session;
  readonly clock: Clock;
  readonly log: Log;
  /** How long the collection and delivery of one job may take once its containers are gone. */
  readonly deliveryTimeoutMs: number;
  readonly fetch?: typeof fetch;
  readonly collect?: typeof collectArtifacts;
  readonly deliver?: typeof deliverJob;
}

export interface AgentRunner {
  readonly runner: JobRunner;
  readonly refused: (job: RefusedJob) => Promise<JobEnd | void>;
}

/** One delivery's gate, deadline and server; all share the job signal and the delivery limit. */
interface DeliveryContext {
  readonly gate: LeaseGate;
  readonly deadline: number;
  /** Uploads end here, so that events and finalize always keep a quarter of the time. */
  readonly collectDeadline: number;
  readonly server: DeliveryServer;
  close(): void;
}

type RunOutcome =
  | { readonly kind: 'silent' }
  | {
      readonly kind: 'deliver';
      readonly result: JobResult;
      readonly collection: Collection;
      readonly window: DeliveryContext;
    };

export function createJobRunner(options: JobRunnerOptions): AgentRunner {
  return {
    runner: (job) => runClaimed(options, job),
    refused: (job) => refuseJob(options, job),
  };
}

async function runClaimed(options: JobRunnerOptions, job: JobContext): Promise<JobEnd> {
  if (job.signal.aborted) {
    return { silent: true };
  }
  const runId = runIdOf(job.plan.runNamespace);
  if (runId === undefined) {
    throw new CliError('the job plan has no run id', { code: 'runner_error' });
  }
  // The server ends the lease `execution_timeout_s` after the claim, delivery included.
  const leaseCap = options.clock.elapsed() + job.plan.executionTimeoutS * 1000;
  const directories = await options.sandbox.directories(job.jobId);
  let keep = false;
  // Set while the sandbox runs, so it holds on the silent path too.
  const containers = { left: false };
  let window: DeliveryContext | undefined;
  try {
    const outcome = await runSandbox(options, { job, runId, directories, leaseCap, containers });
    if (outcome.kind === 'silent') {
      return { silent: true };
    }
    window = outcome.window;
    const delivered = await (options.deliver ?? deliverJob)({
      claim: job.claim,
      runId,
      result: outcome.result,
      ...(outcome.result.kind === 'setup_failed' || containers.left
        ? {}
        : { spoolDirectory: directories.spoolDirectory }),
      outboundDirectory: directories.outboundDirectory,
      collection: outcome.collection,
      server: window.server,
      gate: window.gate,
      clock: options.clock,
      deadline: window.deadline,
      log: options.log,
    });
    keep = delivered.kept;
    return delivered.end;
  } finally {
    window?.close();
    await directories.release({ keep, epoch: job.epoch, spoolInUse: containers.left });
  }
}

interface SandboxRun {
  readonly job: JobContext;
  readonly runId: string;
  readonly directories: JobDirectories;
  readonly leaseCap: number;
  readonly containers: { left: boolean };
}

async function runSandbox(
  options: JobRunnerOptions,
  { job, runId, directories, leaseCap, containers }: SandboxRun,
): Promise<RunOutcome> {
  let collection: Collection = emptyCollection;
  let window: DeliveryContext | undefined;
  let collectFailed = false;
  const open = (): DeliveryContext => (window ??= openDelivery(options, job.signal, leaseCap));
  const left = (): void => {
    containers.left = true;
  };
  let result: EngineResult;
  try {
    const next = sandboxJob(job, directories, executionLimitMs(options, job), left);
    result = await options.sandbox.run(next, async (finished) => {
      if (containers.left) {
        return;
      }
      const collected = await collectInside(options, job, runId, directories, finished, open);
      collection = collected.collection;
      collectFailed = collected.failed;
    });
  } catch {
    if (job.signal.aborted) {
      window?.close();
      return { kind: 'silent' };
    }
    const failed: JobResult = { kind: 'runner_error' };
    return { kind: 'deliver', result: failed, collection, window: open() };
  }
  if (job.signal.aborted || result.kind === 'aborted') {
    window?.close();
    return { kind: 'silent' };
  }
  const effective: JobResult = collectFailed || containers.left ? { kind: 'runner_error' } : result;
  return { kind: 'deliver', result: effective, collection, window: open() };
}

/** The tests stop early enough to leave time for delivery before the server ends the lease. */
function executionLimitMs(options: JobRunnerOptions, job: JobContext): number {
  const whole = job.plan.executionTimeoutS * 1000;
  return whole - Math.min(Math.floor(whole / 5), options.deliveryTimeoutMs);
}

async function collectInside(
  options: JobRunnerOptions,
  job: JobContext,
  runId: string,
  directories: JobDirectories,
  finished: RunFinished,
  open: () => DeliveryContext,
): Promise<{ readonly collection: Collection; readonly failed: boolean }> {
  const { result, workspaceDirectory } = finished;
  if (job.signal.aborted || result.kind === 'aborted' || result.kind === 'setup_failed') {
    return { collection: emptyCollection, failed: false };
  }
  const window = open();
  try {
    const collection = await (options.collect ?? collectArtifacts)({
      workspaceDirectory,
      spoolDirectory: directories.spoolDirectory,
      claim: job.claim,
      runId,
      plan: job.plan,
      holdsSecrets: holdsSecrets(job),
      server: window.server,
      gate: window.gate,
      clock: options.clock,
      deadline: window.collectDeadline,
      log: options.log,
    });
    return { collection, failed: false };
  } catch {
    // The agent could not read or upload the collection; the shard still ends as a runner error.
    return { collection: emptyCollection, failed: true };
  }
}

function holdsSecrets(job: JobContext): boolean {
  return job.secrets.size > 0 || job.plan.artifactPolicy.defaultSensitivity === 'sensitive';
}

function sandboxJob(
  job: JobContext,
  directories: JobDirectories,
  limitMs: number,
  onContainersLeft: () => void,
): SandboxJob {
  return {
    jobId: job.jobId,
    executionLimitMs: limitMs,
    onContainersLeft,
    plan: job.plan,
    producerId: job.claim.producerId,
    secrets: job.secrets,
    spoolDirectory: directories.spoolDirectory,
    signal: job.signal,
  };
}

async function refuseJob(options: JobRunnerOptions, job: RefusedJob): Promise<JobEnd> {
  const runId = refusedRunId(job.claim);
  if (runId === undefined) {
    return { reason: job.reason };
  }
  if (job.signal.aborted) {
    return { silent: true };
  }
  const directories = await options.sandbox.directories(job.claim.jobId);
  const window = openDelivery(options, job.signal);
  let keep = false;
  try {
    const delivered = await (options.deliver ?? deliverJob)({
      claim: job.claim,
      runId,
      result: { kind: 'refused', reason: job.reason },
      outboundDirectory: directories.outboundDirectory,
      collection: emptyCollection,
      server: window.server,
      gate: window.gate,
      clock: options.clock,
      deadline: window.deadline,
      log: options.log,
    });
    keep = delivered.kept;
    return delivered.end;
  } finally {
    window.close();
    await directories.release({ keep, epoch: job.claim.epoch });
  }
}

/** The run id an unchecked spec still names; without it only the reason can be reported. */
function refusedRunId(claim: ClaimedJob): string | undefined {
  if (!isRecord(claim.spec)) {
    return undefined;
  }
  return runIdOf(claim.spec['run_namespace']);
}

function openDelivery(
  options: JobRunnerOptions,
  parent: AbortSignal,
  leaseCap: number = Number.POSITIVE_INFINITY,
): DeliveryContext {
  const now = options.clock.elapsed();
  const deadline = Math.min(now + options.deliveryTimeoutMs, leaseCap);
  const limit = new AbortController();
  const closed = new AbortController();
  const wake = AbortSignal.any([parent, closed.signal]);
  void watchDeadline(options.clock, deadline, wake, limit);
  const gate = createLeaseGate({
    fetch: options.fetch ?? fetch,
    signal: AbortSignal.any([parent, limit.signal]),
    clock: options.clock,
  });
  const server: DeliveryServer = {
    apiUrl: options.apiUrl,
    bearer: {
      token: () => options.session.token(gate.signal),
      refused: () => {
        options.session.forget();
        return Promise.resolve();
      },
    },
  };
  return {
    gate,
    deadline,
    collectDeadline: deadline - Math.floor(Math.max(0, deadline - now) / 4),
    server,
    close: () => {
      closed.abort();
    },
  };
}

async function watchDeadline(
  clock: Clock,
  deadline: number,
  wake: AbortSignal,
  out: AbortController,
): Promise<void> {
  while (!wake.aborted) {
    const left = deadline - clock.elapsed();
    if (left <= 0) {
      out.abort();
      return;
    }
    try {
      await clock.sleep(left, wake);
    } catch {
      return;
    }
  }
}
