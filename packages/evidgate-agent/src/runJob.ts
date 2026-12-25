// One claimed job: check its document, resolve its secrets, run it under its lease and say the agent
// stopped. A job that may not run is never handed to the runner.
import { CliError } from '@evidgate/cli/shared';

import type { ClaimedJob } from './claim.js';
import { checkJobSpec, type JobPlan } from './jobspec.js';
import {
  holdLease,
  reportFinished,
  type JobReason,
  type Lease,
  type LeaseContext,
  type LeaseLoss,
} from './lease.js';
import { resolveSecrets, type SecretHost, type SecretValue } from './secrets.js';

export interface JobContext {
  readonly jobId: string;
  readonly epoch: number;
  /** The claim's own facts: the slot, the manifest and where attempt numbers start. */
  readonly claim: ClaimedJob;
  readonly plan: JobPlan;
  /** By reference, exactly the ones the plan names. */
  readonly secrets: ReadonlyMap<string, SecretValue>;
  /** Aborts when the lease is lost or the agent stops; the runner must end its work then. */
  readonly signal: AbortSignal;
}

/**
 * How a job ended. `silent`: nothing more is sent for this epoch, not even `finished`.
 */
export type JobEnd = { readonly reason: JobReason } | { readonly silent: true };

/** Runs one job. It resolves when the job's work has ended, whatever the outcome. */
export type JobRunner = (job: JobContext) => Promise<JobEnd | void>;

/** A job that may not run, held under its lease while its shard is closed. */
export interface RefusedJob {
  readonly claim: ClaimedJob;
  readonly reason: 'jobspec_invalid' | 'secret_unavailable';
  readonly signal: AbortSignal;
}

export interface JobHost extends LeaseContext {
  readonly secrets: SecretHost;
  readonly runner: JobRunner;
  readonly refused?: (job: RefusedJob) => Promise<JobEnd | void>;
  /** How long an aborted runner may take to end. */
  readonly stopGraceMs: number;
}

export async function runJob(
  host: JobHost,
  job: ClaimedJob,
  deadline: number,
  stop: AbortSignal,
): Promise<void> {
  const lease: Lease = { job, deadline };
  const id = { job_id: job.jobId, epoch: job.epoch };

  const checked = checkJobSpec(job.spec);
  if (!checked.ok) {
    const first = checked.errors[0];
    host.log('jobspec_invalid', {
      ...id,
      pointer: first?.path ?? '',
      keyword: first?.reason ?? '',
    });
    return refuse(host, lease, stop, 'jobspec_invalid');
  }
  const secrets = await resolveSecrets(checked.plan.secretRefs, host.secrets);
  if (!secrets.ok) {
    host.log('secret_unavailable', { ...id, code: secrets.problem, secret_ref: secrets.ref });
    return refuse(host, lease, stop, 'secret_unavailable');
  }
  if (stop.aborted) {
    return;
  }
  host.log('job_started', id);
  await underLease(host, lease, stop, (signal) =>
    host.runner({
      jobId: job.jobId,
      epoch: job.epoch,
      claim: job,
      plan: checked.plan,
      secrets: secrets.values,
      signal,
    }),
  );
}

/** A refused job has nothing to run; its shard is still closed before the agent says it stopped. */
async function refuse(
  host: JobHost,
  lease: Lease,
  stop: AbortSignal,
  reason: RefusedJob['reason'],
): Promise<void> {
  const { refused } = host;
  if (refused === undefined) {
    return finish(host, lease, stop, reason);
  }
  await underLease(
    host,
    lease,
    stop,
    async (signal) => (await refused({ claim: lease.job, reason, signal })) ?? { reason },
  );
}

/** Keeps the lease while `work` runs, then reports how the job ended. */
async function underLease(
  host: JobHost,
  lease: Lease,
  stop: AbortSignal,
  work: (signal: AbortSignal) => Promise<JobEnd | void>,
): Promise<void> {
  const id = { job_id: lease.job.jobId, epoch: lease.job.epoch };
  const abort = new AbortController();
  const done = new AbortController();
  const stopRunner = (): void => abort.abort();
  stop.addEventListener('abort', stopRunner, { once: true });
  const running = settle(host, id, work(abort.signal)).finally(() => done.abort());

  let lost: LeaseLoss | undefined;
  try {
    lost = await holdLease(lease, host, done.signal, stop);
  } finally {
    stop.removeEventListener('abort', stopRunner);
    if (!done.signal.aborted) {
      abort.abort();
      await ended(host, running);
    }
  }
  if (lost !== undefined) {
    host.log('lease_lost', { ...id, code: lost });
    return;
  }
  const end = await running;
  if (end !== undefined && 'silent' in end) {
    host.log('job_abandoned', id);
  } else if (!stop.aborted) {
    await finish(host, lease, stop, end?.reason);
  }
}

async function settle(
  host: JobHost,
  id: { readonly job_id: string; readonly epoch: number },
  running: Promise<JobEnd | void>,
): Promise<JobEnd | void> {
  try {
    return await running;
  } catch {
    // The error's text is the runner's own and may hold a test name or a value; only the fact is logged.
    host.log('job_failed', { ...id, code: 'runner_error' });
    return { reason: 'runner_error' };
  }
}

/** Waits for an aborted runner. A second job never starts beside one that does not end. */
async function ended(host: JobHost, running: Promise<unknown>): Promise<void> {
  const timer = new AbortController();
  const late = host.clock.sleep(host.stopGraceMs, timer.signal).then(
    () => true,
    () => false,
  );
  const stuck = await Promise.race([running.then(() => false), late]);
  timer.abort();
  if (stuck) {
    throw new CliError('the job did not end after it was aborted', { code: 'runner_stuck' });
  }
}

async function finish(
  host: JobHost,
  lease: Lease,
  stop: AbortSignal,
  reason?: JobReason,
): Promise<void> {
  const lost = await reportFinished(lease, host, stop, reason);
  const id = { job_id: lease.job.jobId, epoch: lease.job.epoch };
  if (lost !== undefined) {
    host.log('lease_lost', { ...id, code: lost });
  } else if (!stop.aborted) {
    host.log('job_finished', id);
  }
}
