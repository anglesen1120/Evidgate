// The claim loop: one poll at a time, one job at a time. A new `Idempotency-Key` for every poll, the same
// one again only when its answer was lost.
import { randomUUID } from 'node:crypto';

import { backoffDelay, CliError, retryAfter } from '@evidgate/cli/shared';
import { claimJob } from '@evidgate/sdk';

import { readClaim, type ClaimedJob } from './claim.js';
import { leaseDeadline, refusedAnswer } from './lease.js';
import { runJob, type JobHost } from './runJob.js';
import { bounded, errorCode, type Reply } from './session.js';

type Poll =
  | { readonly kind: 'job'; readonly job: ClaimedJob; readonly deadline: number }
  /** `keepKey`: the answer may exist and be lost, so the same key asks for it again. */
  | { readonly kind: 'none'; readonly keepKey: boolean; readonly atLeastMs: number };

const maxRetryAfterMs = 60_000;
const lostAnswerStatuses: ReadonlySet<number> = new Set([502, 503, 504]);

/**
 * Claims and runs jobs until `stop` (drain) aborts; a claimed job is aborted only by `abort`.
 * @throws {CliError} when the server refuses the agent or breaks the contract, or a job does not end.
 */
export async function pollJobs(
  host: JobHost,
  stop: AbortSignal,
  abort: AbortSignal = stop,
): Promise<void> {
  let key: string | undefined;
  let idle = 0;
  const stopping = AbortSignal.any([stop, abort]);
  while (!stopping.aborted) {
    key ??= randomUUID();
    const poll = await claimOnce(host, key, stopping);
    if (poll.kind === 'job') {
      key = undefined;
      idle = 0;
      await runJob(host, poll.job, poll.deadline, abort);
      continue;
    }
    if (!poll.keepKey) {
      key = undefined;
    }
    idle += 1;
    // 1 s doubling to 30 s, with full jitter.
    const wait = Math.max(backoffDelay(idle + 1, host.clock.random()), poll.atLeastMs);
    await host.clock.sleep(wait, stopping).catch((error: unknown) => {
      if (!stopping.aborted) {
        throw error;
      }
    });
  }
}

async function claimOnce(host: JobHost, key: string, stop: AbortSignal): Promise<Poll> {
  let sentAt = host.clock.elapsed();
  const reply = await host.session.call((headers) => {
    sentAt = host.clock.elapsed();
    return claimJob({
      client: host.client,
      headers: { ...headers, 'Idempotency-Key': key },
      signal: bounded(stop),
    });
  }, stop);
  return judge(host, reply, sentAt, stop);
}

function judge(host: JobHost, reply: Reply, sentAt: number, stop: AbortSignal): Poll {
  const { response } = reply;
  const status = response?.status;
  if (response !== undefined && status === 200) {
    return claimed(host, reply.data, response, sentAt);
  }
  const code = errorCode(reply.error);
  // Asking again helps after a conflict, a rate limit or a server failure; anything else would be
  // answered the same way for ever.
  if (status !== undefined && status !== 409 && status !== 429 && status < 500) {
    throw refusedAnswer('claim', status, reply.error);
  }
  const keepKey = status === undefined || lostAnswerStatuses.has(status);
  const named =
    response === undefined ? undefined : retryAfter(response, host.clock.wall(), { strict: true });
  if (!stop.aborted) {
    host.log('claim_failed', { code: code ?? String(status ?? 'no_answer') });
  }
  return { kind: 'none', keepKey, atLeastMs: Math.min(named ?? 0, maxRetryAfterMs) };
}

function claimed(host: JobHost, data: unknown, response: Response, sentAt: number): Poll {
  const job = readClaim(data);
  if (job === undefined) {
    throw new CliError('the claim was answered with a job the contract does not describe', {
      code: 'contract_violation',
    });
  }
  if (job === null) {
    return { kind: 'none', keepKey: false, atLeastMs: 0 };
  }
  const deadline = leaseDeadline(sentAt, response, job.expiresAt, job.heartbeatMs);
  // A replayed answer can hand back a lease that has ended since it was made.
  if (deadline <= host.clock.elapsed()) {
    host.log('lease_lost', { job_id: job.jobId, epoch: job.epoch, code: 'lease_expired' });
    return { kind: 'none', keepKey: false, atLeastMs: 0 };
  }
  return { kind: 'job', job, deadline };
}
