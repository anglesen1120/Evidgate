// Batch building goes through the CLI's packer, which owns the 500-event and 1 MiB limits,
// the body bytes and the idempotency key.
import { maxBatchBytes, type SpoolEvent } from '@evidgate/cli/shared';

import { OversizedEventError } from '../../../packages/cli/dist/batchErrors.js';
import { maxBatchEvents } from '../../../packages/cli/dist/batchLimits.js';
import { packBatches, type Batch } from '../../../packages/cli/dist/batchPack.js';

import { Refusal } from './errors.js';

export interface BatchSource {
  readonly runId: string;
  readonly producerId: string;
  readonly validate: (line: string, sequence: number) => void;
}

/** Exactly one batch of exactly these events, or a refusal: nothing is split silently. */
export async function packOneBatch(
  source: BatchSource,
  events: readonly SpoolEvent[],
): Promise<Batch> {
  let only: Batch | undefined;
  try {
    for await (const batch of packBatches(asAsync(events), source)) {
      if (only !== undefined) {
        throw new Refusal(
          `${events.length} events do not fit one batch of at most ${maxBatchEvents} events and ${maxBatchBytes} bytes`,
        );
      }
      only = batch;
    }
  } catch (error) {
    // One event too large for any batch is the same refusal, not a failed step.
    if (error instanceof OversizedEventError) throw new Refusal(error.message);
    throw error;
  }
  if (only === undefined) {
    throw new Refusal('a batch needs at least one event');
  }
  return only;
}

/** The producer's events cut into batches of `batchSize`, each built up front. */
export async function packProducer(
  source: BatchSource,
  events: readonly SpoolEvent[],
  batchSize: number,
): Promise<Batch[]> {
  const batches: Batch[] = [];
  for (let from = 0; from < events.length; from += batchSize) {
    batches.push(await packOneBatch(source, events.slice(from, from + batchSize)));
  }
  return batches;
}

/** `sendBatches` and `packBatches` take async iterables. */
export async function* asAsync<T>(items: readonly T[]): AsyncGenerator<T> {
  for (const item of items) {
    yield await Promise.resolve(item);
  }
}
