// The ingest burst: open one run per burst tenant, build every batch, send them on an
// open-loop schedule, finalize each producer, and report.
import { createEnvelopeValidator } from '@evidgate/cli/shared';

import type { Batch } from '../../../packages/cli/dist/batchPack.js';
import { defaultSendDeadlineMs } from '../../../packages/cli/dist/config.js';

import type { Command } from './args.js';
import { Tally } from './attempts.js';
import { packProducer } from './batches.js';
import { deliver, type Delivery } from './deliver.js';
import { Refusal } from './errors.js';
import { credentialsFor, loadFixture, type Credential } from './fixture.js';
import { eventLines, splitEvenly, type ProducerPlan } from './plan.js';
import { latencyStats, type BatchRecord, type BurstResult, type TenantRecord } from './report.js';
import type { Runtime } from './runtime.js';
import { interleave, runOpenLoop } from './schedule.js';
import { finalizeSlot, openRun, type OpenRun, type RunContext } from './session.js';

type BurstCommand = Extract<Command, { name: 'burst' }>;

interface Job {
  readonly run: OpenRun;
  readonly producer: ProducerPlan;
  readonly batch: Batch;
}

interface Sent {
  readonly job: Job;
  readonly delivery: Delivery;
  readonly record: BatchRecord;
}

export async function runBurst(
  runtime: Runtime,
  command: BurstCommand,
): Promise<{ result: BurstResult; serverErrors: number }> {
  const tenants = await loadFixture(runtime, command.fixture);
  const credentials = credentialsFor(
    runtime,
    tenants.filter((tenant) => tenant.role === 'burst'),
  );
  if (credentials.length === 0) {
    throw new Refusal('the fixture has no tenant with role "burst"');
  }
  const context: RunContext = { runtime, apiUrl: command.apiUrl, tally: new Tally() };
  const runs = await openRuns(context, credentials, command.events / 2);
  const jobs = await buildJobs(runtime, runs, command.batchSize);
  const { startedAt, results } = await sendOpenLoop(context, jobs, command.windowMs);
  const endedAt = runtime.clock.now();
  const records = await finalizeRuns(context, runs, results);
  const result = toResult(command, context, records, results, { startedAt, endedAt });
  return { result, serverErrors: context.tally.serverErrors };
}

/** Results are split over all burst producers, so a tenant's load follows its producers. */
async function openRuns(
  context: RunContext,
  credentials: readonly Credential[],
  results: number,
): Promise<OpenRun[]> {
  const producers = credentials.reduce((sum, { tenant }) => sum + tenant.producers, 0);
  const shares = splitEvenly(results, producers);
  const runs: OpenRun[] = [];
  let from = 0;
  for (const credential of credentials) {
    const to = from + credential.tenant.producers;
    runs.push(await openRun(context, credential, shares.slice(from, to)));
    from = to;
  }
  return runs;
}

/** Every batch is built before the window opens, so packing never delays a send. */
async function buildJobs(
  runtime: Runtime,
  runs: readonly OpenRun[],
  batchSize: number,
): Promise<Job[]> {
  const validate = createEnvelopeValidator();
  const occurredAt = new Date(runtime.clock.now()).toISOString();
  const queues: Job[][] = [];
  for (const run of runs) {
    for (const producer of run.producers) {
      const source = { runId: run.runId, producerId: producer.producerId, validate };
      const lines = eventLines(producer, runtime.uuid, occurredAt);
      const batches = await packProducer(source, lines, batchSize);
      queues.push(batches.map((batch) => ({ run, producer, batch })));
    }
  }
  return interleave(queues);
}

function sendOpenLoop(context: RunContext, jobs: readonly Job[], windowMs: number) {
  return runOpenLoop(jobs, windowMs, context.runtime.clock, async (job, offset, plannedAt) => {
    const delivery = await deliver(context, job.run, job.batch, defaultSendDeadlineMs);
    const acked = delivery.accepted > 0 ? 'accepted' : 'duplicate';
    const record: BatchRecord = {
      tenant: job.run.name,
      runId: job.run.runId,
      producerId: job.producer.producerId,
      plannedAtMs: Math.round(offset),
      latencyMs: Math.round(context.runtime.clock.now() - plannedAt),
      events: job.batch.events.length,
      outcome: delivery.failureCode ?? acked,
      attempts: delivery.attempts.length,
    };
    return { job, delivery, record } satisfies Sent;
  });
}

/** Like the CLI, a slot with an unacknowledged batch is left open. */
async function finalizeRuns(
  context: RunContext,
  runs: readonly OpenRun[],
  sent: readonly Sent[],
): Promise<TenantRecord[]> {
  const records: TenantRecord[] = [];
  for (const run of runs) {
    const producers = [];
    for (const producer of run.producers) {
      const own = sent.filter(({ job }) => job.run === run && job.producer === producer);
      const events = producer.results * 2;
      const complete = own.every(({ delivery }) => delivery.failureCode === undefined);
      producers.push({
        producerId: producer.producerId,
        events,
        accepted: own.reduce((sum, { delivery }) => sum + delivery.accepted, 0),
        duplicates: own.reduce((sum, { delivery }) => sum + delivery.duplicates, 0),
        finalizeStatus: complete ? await finalizeSlot(context, run, producer, events) : null,
      });
    }
    const plannedResults = run.producers.reduce((sum, producer) => sum + producer.results, 0);
    records.push({ name: run.name, runs: [{ runId: run.runId, plannedResults, producers }] });
  }
  return records;
}

function toResult(
  command: BurstCommand,
  context: RunContext,
  tenants: readonly TenantRecord[],
  sent: readonly Sent[],
  window: { startedAt: number; endedAt: number },
): BurstResult {
  const rejectedByCode: Record<string, number> = {};
  let accepted = 0;
  let duplicates = 0;
  for (const { delivery, record } of sent) {
    accepted += delivery.accepted;
    duplicates += delivery.duplicates;
    if (delivery.failureCode !== undefined) {
      const before = rejectedByCode[delivery.failureCode] ?? 0;
      rejectedByCode[delivery.failureCode] = before + record.events;
    }
  }
  const seconds = Math.max(window.endedAt - window.startedAt, 1) / 1000;
  return {
    startedAt: new Date(window.startedAt).toISOString(),
    endedAt: new Date(window.endedAt).toISOString(),
    windowSeconds: command.windowMs / 1000,
    batchSize: command.batchSize,
    plannedEvents: command.events,
    accepted,
    duplicates,
    rejectedByCode,
    httpStatus: context.tally.httpStatus,
    latencyMs: latencyStats(sent.map(({ record }) => record.latencyMs)),
    achievedEventsPerSecond: Math.round(((accepted + duplicates) / seconds) * 10) / 10,
    tenants,
    batches: sent.map(({ record }) => record),
  };
}
