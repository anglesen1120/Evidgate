// The hostile spool cases: a secret in the job's own text is redacted from every request body,
// and a spool that holds foreign events, a link or an unterminated chunk sends no events at all.
import { randomUUID } from 'node:crypto';
import { readFile, rm, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { registerSecret, resetSecrets } from '@evidgate/cli/shared';
import { afterEach, describe, expect, it } from 'vitest';

import {
  claim,
  createHarness,
  disposeDeliveryClocks,
  eventLine,
  extOf,
  otherRunId,
  runId,
  scratch,
} from './deliverFixture.testing.js';

afterEach(() => {
  disposeDeliveryClocks();
  resetSecrets();
});

describe('deliverJob hostile spool', () => {
  it('deliverJob_HostileSpool_SecretValueRedactedFromEveryRequestBody', async () => {
    const h = createHarness();
    const secret = 's3cr3t-Value-ABCDEF-0123456789';
    registerSecret(secret);
    await h.seed([
      eventLine({
        sequence: 1,
        ext: { error_summary: `request failed with token=${secret}`, [`${secret}-key`]: 'value' },
      }),
    ]);

    const out = await h.deliver();

    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
    const bodies = h.double.requests.map((request) => request.body);
    expect(bodies.length).toBeGreaterThanOrEqual(2);
    expect(bodies.filter((body) => body.includes(secret))).toEqual([]);
    const ext = extOf(h.double.events[0]);
    expect(ext['error_summary']).toBe('request failed with token=[REDACTED]');
    expect(Object.keys(ext)).toContain('[REDACTED]-key');
    expect(ext['[REDACTED]-key']).toBe('value');
    expect(h.sink.lines.join('')).not.toContain(secret);
  });

  it('deliverJob_HostileSpool_OtherProducerLine_SendsNoEventsAndStoppedBySetupError', async () => {
    const h = createHarness();
    const foreignId = randomUUID();
    await h.seed([eventLine({ sequence: 1, eventId: foreignId, producerId: 'other-producer' })]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: false });
    expect(h.double.requests.map((request) => request.route)).toEqual(['finalize']);
    expect(h.double.events).toEqual([]);
    expect(h.double.requests.some((request) => request.body.includes(foreignId))).toBe(false);
    expect(h.double.finalizes[0]?.body).toMatchObject({
      last_sequence: 0,
      count: 0,
      stopped_by: 'setup_error',
    });
  });

  it('deliverJob_HostileSpool_OtherRunDirectory_NothingSent', async () => {
    const h = createHarness();
    const foreignId = randomUUID();
    await h.seed([eventLine({ sequence: 1, eventId: foreignId })], otherRunId);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
    expect(h.double.events).toEqual([]);
    expect(h.double.finalizes[0]?.body).toMatchObject({ last_sequence: 0, count: 0 });
    expect(h.double.requests.some((request) => request.body.includes(foreignId))).toBe(false);
  });

  it('deliverJob_HostileSpool_LineClaimingOtherRun_RefusesTheSpool', async () => {
    const h = createHarness();
    const foreignId = randomUUID();
    await h.seed([eventLine({ sequence: 1, eventId: foreignId, runId: otherRunId })]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: false });
    expect(h.double.events).toEqual([]);
    expect(h.double.requests.some((request) => request.body.includes(foreignId))).toBe(false);
    expect(h.double.finalizes[0]?.body).toMatchObject({ count: 0, stopped_by: 'setup_error' });
  });

  it('deliverJob_HostileSpool_LinkInPlaceOfChunk_SendsNoEvents', async () => {
    const h = createHarness();
    const line = eventLine({ sequence: 1 });
    await h.seed([line]);
    const chunk = join(h.spoolDirectory, runId, claim.producerId, '000001.jsonl');
    const target = join(scratch.path(), `foreign-chunk-${randomUUID()}.jsonl`);
    await writeFile(target, `${line}\n`, { mode: 0o600 });
    await rm(chunk);
    await symlink(target, chunk);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: false });
    expect(h.double.requests.map((request) => request.route)).toEqual(['finalize']);
    expect(h.double.events).toEqual([]);
    expect(h.double.finalizes[0]?.body).toMatchObject({ count: 0, stopped_by: 'setup_error' });
    expect(h.sink.events().some((row) => row['event'] === 'spool_refused')).toBe(true);
  });

  it('deliverJob_HostileSpool_ChunkWithoutEnd_SendsNoEvents', async () => {
    const h = createHarness();
    const line = eventLine({ sequence: 1 });
    await h.seed([line]);
    const chunk = join(h.spoolDirectory, runId, claim.producerId, '000001.jsonl');
    const content = await readFile(chunk, 'utf8');
    await writeFile(chunk, content.slice(0, -1));
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: false });
    expect(h.double.events).toEqual([]);
    expect(h.double.finalizes[0]?.body).toMatchObject({ count: 0, stopped_by: 'setup_error' });
  });

  it('deliverJob_BrokenSpoolWithFailedTest_ReportsRunnerErrorWithSetupError', async () => {
    const h = createHarness();
    await h.seed([
      eventLine({ sequence: 1, type: 'test.started' }),
      eventLine({ sequence: 2, type: 'test.finished', status: 'failed' }),
      eventLine({ sequence: 4, type: 'run.log' }),
    ]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: false });
    expect(h.double.events).toEqual([]);
    expect(h.double.finalizes[0]?.body).toMatchObject({ count: 0, stopped_by: 'setup_error' });
  });
});
