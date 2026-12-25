// `runs finalize --stopped-by` and the producer's stopped-by marker: explicit flag wins, the
// marker is read under the lock otherwise, a corrupt marker refuses, and the body/key carry
// stopped_by only when it applies.
import { stat, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { writeStoppedBy } from '../spoolStopMarker.js';

import { deriveFinalizeIdempotencyKey } from '../slotFinalize.js';
import {
  accepted,
  apiCalls,
  capture,
  finalizeWith,
  invoke,
  manifestHash,
  producerId,
  runId,
  sentBody,
  shard,
  stubDevFetch,
  useFinalizeSpec,
} from './runsFinalize.testing.js';

describe('runs finalize stopped_by', () => {
  const { writeSpool, devEnv } = useFinalizeSpec();

  it('Finalize_StoppedByFlag_SendsStoppedByAndMovesTheKey', async () => {
    const { spoolDir, producerDir } = await writeSpool({ spooled: 0, acked: 0 });
    const env = await devEnv(spoolDir);
    const stub = stubDevFetch(() => accepted());
    const out = capture();

    await expect(
      invoke(finalizeWith(['--stopped-by', 'shard_timeout']), env, out, stub.fetchImpl),
    ).resolves.toBe(0);

    const [call] = apiCalls(stub);
    expect(sentBody(call)).toMatchObject({ stopped_by: 'shard_timeout' });
    expect(call?.request.headers.get('idempotency-key')).toBe(
      deriveFinalizeIdempotencyKey({
        runId,
        producerId,
        shard,
        lastSequence: 0,
        count: 0,
        manifestHash,
        stoppedBy: 'shard_timeout',
      }),
    );
    await expect(stat(producerDir)).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('Finalize_MarkerOnly_SendsStoppedBy_AndThePurgeRemovesTheMarker', async () => {
    const { spoolDir, producerDir } = await writeSpool({ spooled: 0, acked: 0 });
    await writeStoppedBy({ spoolDir, runId, producerId });
    const env = await devEnv(spoolDir);
    const stub = stubDevFetch(() => accepted());
    const out = capture();

    await expect(invoke(finalizeWith(), env, out, stub.fetchImpl)).resolves.toBe(0);

    const [call] = apiCalls(stub);
    expect(sentBody(call).stopped_by).toBe('shard_timeout');
    await expect(stat(join(producerDir, 'stopped-by'))).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('Finalize_CorruptMarker_IsRefusedUnlessTheFlagSuppliesTheValue', async () => {
    const { spoolDir, producerDir } = await writeSpool({ spooled: 0, acked: 0 });
    await writeFile(join(producerDir, 'stopped-by'), 'canceled\n');
    const env = await devEnv(spoolDir);
    const refusing = stubDevFetch(() => accepted());
    const refused = capture();
    await expect(invoke(finalizeWith(), env, refused, refusing.fetchImpl)).resolves.toBe(3);
    expect(refused.stderr.join('')).toContain('evidgate: error spool_corrupt:');
    expect(apiCalls(refusing)).toHaveLength(0);

    const accepting = stubDevFetch(() => accepted());
    const out = capture();
    await expect(
      invoke(finalizeWith(['--stopped-by', 'shard_timeout']), env, out, accepting.fetchImpl),
    ).resolves.toBe(0);
    expect(sentBody(apiCalls(accepting)[0]).stopped_by).toBe('shard_timeout');
  });

  it('Finalize_BadStoppedByFlag_IsUsageBeforeAnyRequest', async () => {
    const { spoolDir } = await writeSpool({ spooled: 0, acked: 0 });
    const env = await devEnv(spoolDir);
    const stub = stubDevFetch(() => accepted());
    const out = capture();

    await expect(
      invoke(finalizeWith(['--stopped-by', 'canceled']), env, out, stub.fetchImpl),
    ).resolves.toBe(3);
    expect(out.stderr.join('')).toContain('evidgate: error usage:');
    expect(out.stderr.join('')).not.toContain('canceled');
    expect(stub.calls).toHaveLength(0);
  });
});
