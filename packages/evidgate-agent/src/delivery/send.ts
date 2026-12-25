// Draining the outbound spool and finalizing its slot through the lease gate: one request in
// flight, every wait and retry owned by the gate and the delivery deadline, and nothing sent
// after the lease is stale or the caller aborted.
import {
  backoffDelay,
  CliError,
  drainProducers,
  finalizeProducer,
  retryAfter,
  type ProducerSpool,
} from '@evidgate/cli/shared';

import { envelopeValidator } from './rewrite.js';
import { outboundMaxBytes } from './types.js';

import type { Clock } from '../clock.js';
import type { Log } from '../log.js';
import type { ClaimedJob } from '../claim.js';
import type { LeaseGate } from './gate.js';
import type { DeliveryServer } from './types.js';
import type { StoppedBy } from './ending.js';

/** A server-named wait longer than this is clamped; a retry never parks the delivery for long. */
const maxServerWaitMs = 60_000;
const minRetryWaitMs = 250;
const maxAuthRetries = 2;

export interface SendInput {
  readonly claim: ClaimedJob;
  readonly runId: string;
  readonly outbound: ProducerSpool;
  readonly server: DeliveryServer;
  readonly gate: LeaseGate;
  readonly clock: Clock;
  readonly deadline: number;
  readonly log: Log;
  readonly stoppedBy: StoppedBy;
}

export type SendResult =
  | { readonly kind: 'finalized' }
  /** The lease is stale or the caller aborted: nothing more is sent. */
  | { readonly kind: 'silent' }
  | { readonly kind: 'failed'; readonly code: string };

/** What the last request answered, or that it never got an answer. */
type Exchange =
  | { readonly kind: 'transport' }
  | { readonly kind: 'status'; readonly status: number; readonly retryAfterMs?: number };

interface ExchangeTracker {
  readonly fetch: typeof fetch;
  readonly last: () => Exchange | undefined;
  readonly reset: () => void;
}

/** The fetch the CLI sender and finalize call, remembering what the last request did. */
function trackExchanges(input: SendInput): ExchangeTracker {
  let last: Exchange | undefined;
  const wrapped: typeof fetch = async (request, init) => {
    try {
      const response = await input.gate.fetch(request, init);
      const asked = retryAfter(response, input.clock.wall());
      last = {
        kind: 'status',
        status: response.status,
        ...(asked === undefined ? {} : { retryAfterMs: asked }),
      };
      return response;
    } catch (error) {
      if (!input.gate.signal.aborted) {
        last = { kind: 'transport' };
      }
      throw error;
    }
  };
  return {
    fetch: wrapped,
    last: () => last,
    reset: () => {
      last = undefined;
    },
  };
}

/**
 * Drains the outbound spool once and finalizes it, retrying a transient failure until the
 * deadline. Each attempt resumes from the spool cursor, so an answer lost after the server
 * applied it becomes a duplicate ack instead of a second event.
 */
export async function sendDelivery(input: SendInput): Promise<SendResult> {
  const tracker = trackExchanges(input);
  let authRetries = 0;
  for (let attempt = 1; ; attempt += 1) {
    if (input.gate.stale || input.gate.signal.aborted) {
      return { kind: 'silent' };
    }
    tracker.reset();
    try {
      await sendOnce(input, tracker);
      return { kind: 'finalized' };
    } catch (error) {
      const exchange = tracker.last();
      if (input.gate.stale || input.gate.signal.aborted) {
        return { kind: 'silent' };
      }
      const code = error instanceof CliError ? error.code : 'delivery_failed';
      if (code === 'deadline_reached') {
        return outOfTime(input);
      }
      if (!isRetryable(exchange, code)) {
        input.log('delivery_failed', { job_id: input.claim.jobId, epoch: input.claim.epoch, code });
        return { kind: 'failed', code };
      }
      authRetries = exchange?.kind === 'status' && exchange.status === 401 ? authRetries + 1 : 0;
      if (authRetries > maxAuthRetries) {
        input.log('delivery_failed', {
          job_id: input.claim.jobId,
          epoch: input.claim.epoch,
          code: 'unauthorized',
        });
        return { kind: 'failed', code: 'unauthorized' };
      }
      const wait = waitBeforeRetry(input, exchange, attempt);
      if (wait === undefined) {
        return outOfTime(input);
      }
      try {
        await input.gate.sleep(wait);
      } catch {
        return { kind: 'silent' };
      }
    }
  }
}

/** No time left: say nothing, so that the lease lapses and the job runs again. */
function outOfTime(input: SendInput): SendResult {
  const { jobId, epoch } = input.claim;
  input.log('delivery_failed', { job_id: jobId, epoch, code: 'deadline_reached' });
  return { kind: 'silent' };
}

async function sendOnce(input: SendInput, tracker: ExchangeTracker): Promise<void> {
  const remaining = input.deadline - input.clock.elapsed();
  if (remaining <= 0) {
    throw new CliError('the delivery deadline passed', { code: 'deadline_reached' });
  }
  const { claim, clock } = input;
  const deps = {
    fetch: tracker.fetch,
    sleep: (ms: number) => input.gate.sleep(ms),
    now: () => clock.elapsed(),
    random: () => clock.random(),
    signal: input.gate.signal,
  };
  await drainProducers({
    server: { apiUrl: input.server.apiUrl },
    bearer: input.server.bearer,
    runId: input.runId,
    onlyProducer: claim.producerId,
    spoolDir: input.outbound.spoolDir,
    maxBytes: outboundMaxBytes,
    sendDeadlineMs: remaining,
    validate: envelopeValidator(),
    seams: deps,
    maxInFlight: 1,
  });
  const left = input.deadline - clock.elapsed();
  if (left <= 0) {
    throw new CliError('the delivery deadline passed', { code: 'deadline_reached' });
  }
  const job = { job_id: claim.jobId, epoch: claim.epoch };
  await finalizeProducer({
    server: input.server,
    bearer: input.server.bearer,
    deps: { ...deps, now: () => clock.elapsed() },
    io: { stderr: () => input.log('spool_purge_warning', job) },
    spool: input.outbound,
    runId: input.runId,
    producerId: claim.producerId,
    shard: claim.shard,
    manifestHash: claim.manifestHash,
    keepSpool: false,
    ...(input.stoppedBy === undefined ? {} : { stoppedBy: input.stoppedBy }),
    report: (slot) => input.log('delivery_finalized', { ...job, count: slot.count }),
  });
}

/**
 * A transient answer is worth another attempt: a lost connection, 401, 408, 429 or a 5xx, and a
 * token exchange that could not be made, which the delivery's own requests never see.
 */
function isRetryable(exchange: Exchange | undefined, code: string): boolean {
  if (code === 'sign_in_unavailable') {
    return true;
  }
  if (exchange === undefined) {
    return false;
  }
  if (exchange.kind === 'transport') {
    return true;
  }
  const status = exchange.status;
  if (status === 401 || status === 408 || status === 429) {
    return true;
  }
  if (status >= 500 && status <= 599) {
    return true;
  }
  return code === 'transport_failed';
}

/**
 * The wait before the next attempt: the server's `Retry-After` when it named one, never less
 * than the jittered backoff, and `undefined` when the wait would reach the deadline.
 */
function waitBeforeRetry(
  input: SendInput,
  exchange: Exchange | undefined,
  attempt: number,
): number | undefined {
  const remaining = input.deadline - input.clock.elapsed();
  if (remaining <= 0) {
    return undefined;
  }
  const asked = exchange?.kind === 'status' ? (exchange.retryAfterMs ?? 0) : 0;
  const floor = Math.max(backoffDelay(attempt, input.clock.random()), minRetryWaitMs);
  const wait = Math.max(Math.min(asked, maxServerWaitMs), floor);
  return wait >= remaining ? undefined : wait;
}
