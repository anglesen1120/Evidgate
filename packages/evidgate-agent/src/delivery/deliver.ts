// One job's delivery: read the job's untrusted spool into an agent-private one, decide how the
// shard ended, send the events, close the slot, and hand the heartbeat back to the caller.
import { CliError, ProducerSpool } from '@evidgate/cli/shared';

import { endingOf } from './ending.js';
import { copyEvents, type RewriteContext, type TestSummary } from './rewrite.js';
import { sendDelivery } from './send.js';
import { readJobSpool } from './spoolReader.js';
import { outboundMaxBytes } from './types.js';

import type { Clock } from '../clock.js';
import type { ClaimedJob } from '../claim.js';
import type { Log } from '../log.js';
import type { JobEnd } from '../runJob.js';
import type { JobResult } from './ending.js';
import type { LeaseGate } from './gate.js';
import type { Collection, DeliveryServer } from './types.js';

export type { JobResult } from './ending.js';

export interface DeliverInput {
  readonly claim: ClaimedJob;
  readonly runId: string;
  readonly result: JobResult;
  /** What the job wrote (untrusted); absent when nothing ran. */
  readonly spoolDirectory?: string;
  /** Agent-private; the only copy that is sent. */
  readonly outboundDirectory: string;
  readonly collection: Collection;
  readonly server: DeliveryServer;
  readonly gate: LeaseGate;
  readonly clock: Clock;
  /** On `clock.elapsed()`. */
  readonly deadline: number;
  readonly log: Log;
}

export interface Delivered {
  readonly end: JobEnd;
  /** `kept`: the outbound directory still holds redacted events that could not be delivered. */
  readonly kept: boolean;
}

/** What the outbound spool holds after the job's spool was read and rewritten. */
interface Prepared {
  readonly outbound: ProducerSpool;
  readonly tests: TestSummary;
  readonly brokenSpool: boolean;
}

const noTests: TestSummary = { failed: false, unfinished: false };

export async function deliverJob(input: DeliverInput): Promise<Delivered> {
  const { claim, runId, result, log } = input;
  if (result.kind === 'aborted') {
    return { end: { silent: true }, kept: false };
  }
  const job = { job_id: claim.jobId, epoch: claim.epoch };
  let outbound: ProducerSpool;
  try {
    outbound = await freshOutbound(input.outboundDirectory, runId, claim.producerId);
  } catch (error) {
    log('delivery_failed', { ...job, code: codeOf(error) });
    return { end: { reason: 'runner_error' }, kept: false };
  }
  let prepared: Prepared;
  try {
    prepared = await prepare(input, outbound);
  } catch (error) {
    log('delivery_failed', { ...job, code: codeOf(error) });
    // The copy could not be made: close the shard without events rather than leave it open.
    try {
      prepared = { outbound: await resetOutbound(outbound), tests: noTests, brokenSpool: true };
    } catch {
      return { end: { reason: 'runner_error' }, kept: await hasUnsent(outbound) };
    }
  }
  const ending = endingOf({
    result,
    tests: prepared.tests,
    brokenSpool: prepared.brokenSpool,
    violations: input.collection.violations,
  });
  const sent = await sendDelivery({
    claim,
    runId,
    outbound: prepared.outbound,
    server: input.server,
    gate: input.gate,
    clock: input.clock,
    deadline: input.deadline,
    log,
    stoppedBy: ending.stoppedBy,
  });
  if (sent.kind === 'finalized') {
    return { end: { reason: ending.reason }, kept: false };
  }
  const kept = await hasUnsent(prepared.outbound);
  if (sent.kind === 'silent') {
    return { end: { silent: true }, kept };
  }
  return { end: { reason: 'runner_error' }, kept };
}

/** Reads the job's own producer directory (when one ran) into the outbound spool. */
async function prepare(input: DeliverInput, outbound: ProducerSpool): Promise<Prepared> {
  const { claim, runId, result, spoolDirectory, log } = input;
  const id = { job_id: claim.jobId, epoch: claim.epoch };
  if (spoolDirectory === undefined || result.kind === 'refused') {
    return { outbound, tests: noTests, brokenSpool: false };
  }
  const verdict = await readJobSpool({ spoolDirectory, runId, producerId: claim.producerId });
  if (verdict.kind === 'empty') {
    return { outbound, tests: noTests, brokenSpool: false };
  }
  if (verdict.kind === 'broken') {
    log('spool_refused', { ...id, code: verdict.reason });
    return { outbound: await resetOutbound(outbound), tests: noTests, brokenSpool: true };
  }
  const ctx: RewriteContext = { claim, runId, collection: input.collection };
  const copied = await copyEvents(verdict.events, outbound, ctx);
  if (copied.kind === 'refused') {
    log('spool_refused', { ...id, code: 'line_refused' });
    return { outbound: await resetOutbound(outbound), tests: noTests, brokenSpool: true };
  }
  return { outbound, tests: copied.summary, brokenSpool: false };
}

/** A 0700 producer spool under `spoolDir`, empty even if an earlier attempt left chunks. */
async function freshOutbound(
  spoolDir: string,
  runId: string,
  producerId: string,
): Promise<ProducerSpool> {
  const spool = await ProducerSpool.open({
    spoolDir,
    runId,
    producerId,
    maxBytes: outboundMaxBytes,
    createIfMissing: true,
  });
  await spool.purge();
  return await ProducerSpool.open({
    spoolDir,
    runId,
    producerId,
    maxBytes: outboundMaxBytes,
    createIfMissing: true,
  });
}

function resetOutbound(spool: ProducerSpool): Promise<ProducerSpool> {
  return freshOutbound(spool.spoolDir, spool.runId, spool.producerId);
}

async function hasUnsent(spool: ProducerSpool): Promise<boolean> {
  try {
    return (await spool.unsentRange()) !== null;
  } catch {
    return true;
  }
}

function codeOf(error: unknown): string {
  return error instanceof CliError ? error.code : 'delivery_failed';
}
