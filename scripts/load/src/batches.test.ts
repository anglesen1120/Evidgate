import { describe, expect, it } from 'vitest';

import { packOneBatch } from './batches.js';
import { Refusal } from './errors.js';
import { uuidFrom } from './fakes.testing.js';

const source = { runId: uuidFrom(1), producerId: 'shard-1', validate: () => undefined };

function event(sequence: number, lineBytes?: number) {
  const eventId = uuidFrom(sequence);
  const fields = { event_id: eventId, producer_id: 'shard-1', sequence, pad: '' };
  const pad = lineBytes === undefined ? 0 : lineBytes - JSON.stringify(fields).length;
  const line = JSON.stringify({ ...fields, pad: 'x'.repeat(pad) });
  return { sequence, eventId, line, lineBytes: line.length + 1, chunk: 'c', lineNumber: sequence };
}

const many = (count: number) => Array.from({ length: count }, (_, index) => event(index + 1));

/** Two events whose body `{"events":[a,b]}` has exactly `bytes` bytes. */
function twoEventsOfBody(bytes: number) {
  const lines = bytes - '{"events":[,]}'.length;
  return [event(1, Math.floor(lines / 2)), event(2, Math.ceil(lines / 2))];
}

describe('packOneBatch', () => {
  it('builds 500 events as one batch and refuses 501', async () => {
    await expect(packOneBatch(source, many(500))).resolves.toMatchObject({ lastSequence: 500 });
    await expect(packOneBatch(source, many(501))).rejects.toThrow(Refusal);
  });

  it('allows a body of exactly 1 MiB and refuses one byte more', async () => {
    const full = await packOneBatch(source, twoEventsOfBody(1_048_576));
    expect(full.body.byteLength).toBe(1_048_576);
    await expect(packOneBatch(source, twoEventsOfBody(1_048_577))).rejects.toThrow(Refusal);
  });

  it('refuses one event too large for any batch', async () => {
    await expect(packOneBatch(source, [event(1, 1_048_576)])).rejects.toThrow(Refusal);
  });
});
