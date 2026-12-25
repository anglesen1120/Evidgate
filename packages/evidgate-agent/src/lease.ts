// One job's lease: heartbeats that keep it, and the moment it has to be given up. The end is counted on
// this host's clock from the server's own two timestamps, never by comparing the server's time with ours.
import { backoffDelay, CliError, retryAfter } from '@evidgate/cli/shared';
import { heartbeatJob, type Client } from '@evidgate/sdk';

import { isDateTime, isRecord, type ClaimedJob } from './claim.js';
import { waitElapsed, type Clock } from './clock.js';
import type { Log } from './log.js';
import {
  bounded,
  errorCode,
  requestId,
  requestTimeoutMs,
  type Reply,
  type Session,
} from './session.js';

export interface LeaseContext {
  readonly client: Client;
  readonly session: Session;
  readonly clock: Clock;
  readonly log: Log;
}

export interface Lease {
  readonly job: ClaimedJob;
  /** On `clock.elapsed()`; moved by every accepted heartbeat. */
  deadline: number;
}

/** Why the job ended, in the contract's words; sent only with `finished`. */
export type JobReason =
  | 'completed'
  | 'tests_failed'
  | 'jobspec_invalid'
  | 'secret_unavailable'
  | 'setup_failed'
  | 'limit_reached'
  | 'artifact_policy'
  | 'runner_error';

/** Why the lease is no longer this agent's. Nothing more is sent for its epoch. */
export type LeaseLoss = 'stale_lease' | 'job_finished' | 'job_not_found' | 'lease_expired';

type BeatStatus =
  { readonly status: 'running' } | { readonly status: 'finished'; readonly reason?: JobReason };

type Beat =
  | { readonly kind: 'accepted' }
  | { readonly kind: 'lost'; readonly loss: LeaseLoss }
  /** `askedMs` is the server's `Retry-After`, 0 when it named none. */
  | { readonly kind: 'retry'; readonly backoffMs: number; readonly askedMs: number };

// The `Date` header is cut to the second, so the server's time may be almost a second later than it says.
const dateResolutionMs = 1000;
const maxRetryAfterMs = 60_000;
const minRetryMs = 250;

/**
 * When the lease ends on this host's clock. `sentAt` is before the server answered, so the result is never
 * later than the server's own expiry. Without a `Date` header the shortest lease the server can grant is
 * assumed: three heartbeat intervals.
 */
export function leaseDeadline(
  sentAt: number,
  response: Response,
  expiresAt: string,
  heartbeatMs: number,
): number {
  const remaining = Date.parse(expiresAt) - Date.parse(response.headers.get('date') ?? '');
  return sentAt + (Number.isFinite(remaining) ? remaining - dateResolutionMs : 3 * heartbeatMs);
}

/**
 * Heartbeats `running` until `done` or `stop` aborts (undefined) or the lease is lost. One request is in
 * flight at a time, and `stop` cancels it.
 * @throws {CliError} when the server refuses the agent or breaks the contract.
 */
export async function holdLease(
  lease: Lease,
  context: LeaseContext,
  done: AbortSignal,
  stop: AbortSignal,
): Promise<LeaseLoss | undefined> {
  const ended = AbortSignal.any([done, stop]);
  let wait = 0;
  let failures = 0;
  for (;;) {
    if (!(await pause(lease, context.clock, wait, ended))) {
      return undefined;
    }
    const beat = await heartbeat(lease, context, { status: 'running' }, failures, stop);
    if (beat.kind === 'lost') {
      return beat.loss;
    }
    failures = beat.kind === 'retry' ? failures + 1 : 0;
    // ±20 %, so agents started together do not beat together.
    const interval = lease.job.heartbeatMs * (0.8 + 0.4 * context.clock.random());
    wait =
      beat.kind === 'retry' ? retryWait(beat, interval, lease, context.clock.elapsed()) : interval;
  }
}

/**
 * The server's `Retry-After` is honoured even past the usual beat, but never beyond half of what is
 * left of the lease: waiting longer would give the job up without asking again.
 */
function retryWait(
  beat: Extract<Beat, { kind: 'retry' }>,
  usualMs: number,
  lease: Lease,
  now: number,
): number {
  return Math.max(
    Math.min(beat.backoffMs, usualMs),
    Math.min(beat.askedMs, (lease.deadline - now) / 2),
  );
}

/** Reports that the agent stopped, trying for as long as the lease lasts. */
export async function reportFinished(
  lease: Lease,
  context: LeaseContext,
  stop: AbortSignal,
  reason?: JobReason,
): Promise<LeaseLoss | undefined> {
  const status = { status: 'finished', ...(reason === undefined ? {} : { reason }) } as const;
  for (let failures = 0; ; failures += 1) {
    if (stop.aborted) {
      return undefined;
    }
    const beat = await heartbeat(lease, context, status, failures, stop);
    if (beat.kind !== 'retry') {
      return beat.kind === 'lost' ? beat.loss : undefined;
    }
    const wait = retryWait(beat, Number.POSITIVE_INFINITY, lease, context.clock.elapsed());
    if (!(await pause(lease, context.clock, wait, stop))) {
      return undefined;
    }
  }
}

/** Waits, but not past the lease's end. False when `signal` aborted. */
async function pause(
  lease: Lease,
  clock: Clock,
  ms: number,
  signal: AbortSignal,
): Promise<boolean> {
  if (signal.aborted) {
    return false;
  }
  try {
    await waitElapsed(clock, Math.min(ms, lease.deadline - clock.elapsed()), signal);
  } catch (error) {
    if (signal.aborted) {
      return false;
    }
    throw error;
  }
  return !signal.aborted;
}

async function heartbeat(
  lease: Lease,
  context: LeaseContext,
  status: BeatStatus,
  failures: number,
  stop: AbortSignal,
): Promise<Beat> {
  const sentAt = context.clock.elapsed();
  if (sentAt >= lease.deadline) {
    return { kind: 'lost', loss: 'lease_expired' };
  }
  const reply = await sendBeforeDeadline(lease, context, status, lease.deadline - sentAt, stop);
  if (reply === undefined) {
    return { kind: 'lost', loss: 'lease_expired' };
  }
  // A request the shutdown cancelled says nothing about the lease.
  if (stop.aborted && reply.response === undefined) {
    return { kind: 'retry', backoffMs: 0, askedMs: 0 };
  }
  return judge(lease, context, reply, sentAt, failures);
}

/** The reply, or undefined when the lease ended while it was still awaited. */
async function sendBeforeDeadline(
  lease: Lease,
  context: LeaseContext,
  status: BeatStatus,
  remainingMs: number,
  stop: AbortSignal,
): Promise<Reply | undefined> {
  const { job } = lease;
  const request = new AbortController();
  const timer = new AbortController();
  const expired = waitElapsed(context.clock, remainingMs, timer.signal).then(
    () => undefined,
    () => undefined,
  );
  // One attempt may not use up the lease: a hung request is given up early enough to ask again.
  const attemptMs = Math.min(requestTimeoutMs, job.heartbeatMs, Math.ceil(remainingMs / 3));
  void waitElapsed(context.clock, attemptMs, timer.signal).then(
    () => request.abort(),
    () => undefined,
  );
  const cancelled = AbortSignal.any([request.signal, stop]);
  const sent = context.session.call(
    (headers) =>
      heartbeatJob({
        client: context.client,
        path: { j: job.jobId },
        body: { lease_id: job.leaseId, epoch: job.epoch, ...status },
        headers: { ...headers },
        signal: bounded(cancelled),
      }),
    cancelled,
    attemptMs / 2,
  );
  try {
    return await Promise.race([sent, expired]);
  } finally {
    timer.abort();
    request.abort();
  }
}

function judge(
  lease: Lease,
  context: LeaseContext,
  reply: Reply,
  sentAt: number,
  failures: number,
): Beat {
  const status = reply.response?.status;
  if (reply.response !== undefined && status === 200) {
    lease.deadline = leaseDeadline(
      sentAt,
      reply.response,
      acceptedExpiry(lease.job, reply.data),
      lease.job.heartbeatMs,
    );
    return { kind: 'accepted' };
  }
  const code = errorCode(reply.error);
  if (status === 409) {
    return { kind: 'lost', loss: code === 'job_finished' ? 'job_finished' : 'stale_lease' };
  }
  if (status === 404) {
    return { kind: 'lost', loss: 'job_not_found' };
  }
  if (status === undefined || status === 429 || status >= 500) {
    const named =
      reply.response === undefined
        ? undefined
        : retryAfter(reply.response, context.clock.wall(), { strict: true });
    const backoff = Math.max(backoffDelay(failures + 2, context.clock.random()), minRetryMs);
    context.log('heartbeat_failed', {
      job_id: lease.job.jobId,
      epoch: lease.job.epoch,
      code: code ?? String(status ?? 'no_answer'),
    });
    return { kind: 'retry', backoffMs: backoff, askedMs: Math.min(named ?? 0, maxRetryAfterMs) };
  }
  throw refusedAnswer('heartbeat', status, reply.error);
}

/** The error that stops the agent on an answer that would be the same however often it asked. */
export function refusedAnswer(what: string, status: number, error: unknown): CliError {
  const code = errorCode(error);
  const id = requestId(error);
  return new CliError(`the ${what} was answered ${status}${code === undefined ? '' : ` ${code}`}`, {
    code: status === 403 ? 'forbidden' : 'contract_violation',
    ...(id === undefined ? {} : { requestId: id }),
  });
}

function acceptedExpiry(job: ClaimedJob, data: unknown): string {
  if (
    !isRecord(data) ||
    data.job_id !== job.jobId ||
    data.lease_id !== job.leaseId ||
    data.epoch !== job.epoch ||
    !isDateTime(data.expires_at)
  ) {
    throw new CliError('the heartbeat was answered for another lease or without its expiry', {
      code: 'contract_violation',
    });
  }
  return data.expires_at;
}
