// Shared fixtures of the delivery tests: one claimed job, an event line builder and a harness
// that wires the fake server, the fake clock and the lease gate the way delivery does.
import { randomUUID } from 'node:crypto';
import { join } from 'node:path';

import { defaultSpoolMaxBytes, ProducerSpool } from '@evidgate/cli/shared';

import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';
import { createLogSink, type LogSink } from '../logSink.testing.js';
import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { deliverJob, type Delivered } from './deliver.js';
import { createDeliveryServerDouble, type DeliveryServerDouble } from './deliveryServer.testing.js';
import { createLeaseGate, type LeaseGate } from './gate.js';
import { emptyCollection, type Collection } from './types.js';

import type { ClaimedJob } from '../claim.js';
import type { JobResult } from './ending.js';
import type { DeliveryServer } from './types.js';

export const scratch = useScratchDirectory();
const clocks: FakeClock[] = [];

/** Disposes every fake clock a test created; call from `afterEach`. */
export function disposeDeliveryClocks(): void {
  for (const clock of clocks.splice(0)) {
    clock.dispose();
  }
}

export const runId = 'run-s809';
export const otherRunId = 'run-s810-other';
export const claim: ClaimedJob = {
  jobId: '0192f0c1-0000-7000-8000-00000000b001',
  leaseId: '0192f0c1-0000-7000-8000-00000000c001',
  epoch: 3,
  expiresAt: '2031-06-01T12:10:00.000Z',
  heartbeatMs: 2000,
  spec: {},
  producerId: 'shard-1',
  shard: 1,
  manifestHash: `sha256:${'a'.repeat(64)}`,
  disabledKinds: [],
  attemptOffset: 4,
};
const executionKey = 'b'.repeat(64);

interface EventFields {
  readonly sequence: number;
  readonly eventId?: string;
  readonly producerId?: string;
  readonly type?: string;
  readonly executionKey?: string;
  readonly attemptNo?: number;
  readonly status?: string;
  readonly artifactIds?: readonly string[];
  readonly ext?: Record<string, unknown>;
  readonly runId?: string;
}

export function eventLine(fields: EventFields): string {
  const event: Record<string, unknown> = {
    schema_version: 1,
    event_id: fields.eventId ?? randomUUID(),
    producer_id: fields.producerId ?? claim.producerId,
    sequence: fields.sequence,
    execution_key: fields.executionKey ?? executionKey,
    attempt_no: fields.attemptNo ?? 1,
    type: fields.type ?? 'run.log',
    occurred_at: '2031-06-01T12:00:00.000Z',
    ext: { schema: 'evidgate.ext.v1', ...(fields.ext ?? {}) },
  };
  if (fields.status !== undefined) event['status'] = fields.status;
  if (fields.artifactIds !== undefined) event['artifact_ids'] = fields.artifactIds;
  if (fields.runId !== undefined) event['run_id'] = fields.runId;
  return JSON.stringify(event);
}

export function extOf(event: Record<string, unknown> | undefined): Record<string, unknown> {
  const ext = event?.['ext'];
  return typeof ext === 'object' && ext !== null && !Array.isArray(ext)
    ? (ext as Record<string, unknown>)
    : {};
}

export interface DeliverOptions {
  readonly result?: JobResult;
  readonly collection?: Collection;
  readonly spool?: false;
  readonly deadlineMs?: number;
  readonly server?: DeliveryServer;
}

export interface Harness {
  readonly clock: FakeClock;
  readonly double: DeliveryServerDouble;
  readonly gate: LeaseGate;
  readonly sink: LogSink;
  readonly spoolDirectory: string;
  readonly outboundDirectory: string;
  seed(lines: readonly string[], seedRun?: string, producer?: string): Promise<void>;
  deliver(options?: DeliverOptions): Promise<Delivered>;
}

export function createHarness(): Harness {
  const clock = createFakeClock();
  clocks.push(clock);
  const aborter = new AbortController();
  const double = createDeliveryServerDouble({ claim, runId });
  const gate = createLeaseGate({ fetch: double.fetch, signal: aborter.signal, clock });
  const sink = createLogSink(() => clock.wall());
  const spoolDirectory = join(scratch.path(), `spool-${randomUUID()}`);
  const outboundDirectory = join(scratch.path(), `outbound-${randomUUID()}`);
  return {
    clock,
    double,
    gate,
    sink,
    spoolDirectory,
    outboundDirectory,
    async seed(lines, seedRun = runId, producer = claim.producerId) {
      const handle = await ProducerSpool.open({
        spoolDir: spoolDirectory,
        runId: seedRun,
        producerId: producer,
        maxBytes: defaultSpoolMaxBytes,
        createIfMissing: true,
      });
      await handle.append(lines);
    },
    async deliver(options = {}) {
      const result = options.result ?? { kind: 'finished', exitCode: 0 };
      return await deliverJob({
        claim,
        runId,
        result,
        ...(options.spool === false ? {} : { spoolDirectory }),
        outboundDirectory,
        collection: options.collection ?? emptyCollection,
        server: options.server ?? double.server,
        gate,
        clock,
        deadline: clock.elapsed() + (options.deadlineMs ?? 60_000),
        log: sink.log,
      });
    },
  };
}
