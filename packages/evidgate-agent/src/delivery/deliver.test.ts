// The delivery of one job's results against a fake events/finalize server: the spool is
// untrusted input, every request goes through the lease gate, and the ending decides both the
// finalize's stopped_by and the heartbeat's reason.
import { randomUUID } from 'node:crypto';

import { CliError, ProducerSpool, resetSecrets } from '@evidgate/cli/shared';
import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  claim,
  createHarness,
  disposeDeliveryClocks,
  eventLine,
  extOf,
} from './deliverFixture.testing.js';

import type { Collection } from './types.js';

afterEach(() => {
  disposeDeliveryClocks();
  resetSecrets();
});

describe('deliverJob', () => {
  it('deliverJob_FinishedClean_RewritesEventsFinalizesAndReportsCompleted', async () => {
    const h = createHarness();
    const placeholderId = randomUUID();
    const skippedId = randomUUID();
    const unknownId = randomUUID();
    const realId = randomUUID();
    const collection: Collection = {
      artifacts: new Map([
        [placeholderId, { artifactId: realId }],
        [skippedId, { skipped: 'attachment_over_cap' }],
      ]),
      violations: 0,
    };
    await h.seed([
      eventLine({ sequence: 1, type: 'test.started', ext: { capability: { name: 'adapter' } } }),
      eventLine({ sequence: 2, type: 'test.finished', status: 'passed' }),
      eventLine({
        sequence: 3,
        artifactIds: [placeholderId, unknownId, skippedId],
        ext: {
          attachments: [
            {
              name: 'trace.zip',
              kind: 'trace',
              sensitive: false,
              outcome: 'uploaded',
              artifact_id: placeholderId,
            },
            {
              name: 'shot.png',
              kind: 'screenshot',
              sensitive: false,
              outcome: 'uploaded',
              artifact_id: skippedId,
            },
            {
              name: 'unmapped.txt',
              kind: 'screenshot',
              sensitive: false,
              outcome: 'uploaded',
              artifact_id: unknownId,
            },
          ],
        },
      }),
    ]);

    const out = await h.deliver({ collection });

    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
    expect(h.double.violations).toEqual([]);
    expect(h.double.requests.map((request) => request.route)).toEqual(['events', 'finalize']);
    expect(h.double.events.map((event) => event['sequence'])).toEqual([1, 2, 3]);
    expect(
      h.double.events.every(
        (event) =>
          event['job_id'] === claim.jobId &&
          event['epoch'] === claim.epoch &&
          event['producer_id'] === claim.producerId &&
          event['attempt_no'] === 5,
      ),
    ).toBe(true);
    expect('capability' in extOf(h.double.events[0])).toBe(false);
    const third = h.double.events[2];
    expect(third?.['artifact_ids']).toEqual([realId]);
    const attachments = extOf(third)['attachments'];
    expect(Array.isArray(attachments) ? attachments : []).toEqual([
      {
        name: 'trace.zip',
        kind: 'trace',
        sensitive: false,
        outcome: 'uploaded',
        artifact_id: realId,
      },
      {
        name: 'shot.png',
        kind: 'screenshot',
        sensitive: false,
        outcome: 'skipped',
        code: 'attachment_over_cap',
      },
      {
        name: 'unmapped.txt',
        kind: 'screenshot',
        sensitive: false,
        outcome: 'skipped',
        code: 'not_uploaded',
      },
    ]);
    expect(h.double.finalizes[0]?.body).toEqual({
      producer_id: claim.producerId,
      shard: claim.shard,
      last_sequence: 3,
      count: 3,
      manifest_hash: claim.manifestHash,
    });
    expect(h.double.finalizes[0]?.idempotencyKey.length).toBeGreaterThan(0);
  });

  it('deliverJob_SetupFailedEngineResult_SendsStoppedBySetupError', async () => {
    const h = createHarness();
    const out = await h.deliver({
      result: { kind: 'setup_failed', phase: 'install', code: 'install_failed' },
      spool: false,
    });
    expect(out).toEqual({ end: { reason: 'setup_failed' }, kept: false });
    expect(h.double.requests.map((request) => request.route)).toEqual(['finalize']);
    expect(h.double.finalizes[0]?.body).toMatchObject({
      stopped_by: 'setup_error',
      last_sequence: 0,
      count: 0,
    });
  });

  it('deliverJob_WallClockLimit_SendsStoppedByShardTimeout', async () => {
    const h = createHarness();
    const out = await h.deliver({ result: { kind: 'limit', limit: 'wall_clock' }, spool: false });
    expect(out).toEqual({ end: { reason: 'limit_reached' }, kept: false });
    expect(h.double.finalizes[0]?.body['stopped_by']).toBe('shard_timeout');
  });

  it('deliverJob_MemoryLimit_SendsStoppedBySetupError', async () => {
    const h = createHarness();
    const out = await h.deliver({ result: { kind: 'limit', limit: 'memory' }, spool: false });
    expect(out).toEqual({ end: { reason: 'limit_reached' }, kept: false });
    expect(h.double.finalizes[0]?.body['stopped_by']).toBe('setup_error');
  });

  it('deliverJob_FinishedWithNoEvents_FinalizesWithZeroCountAndNoStoppedBy', async () => {
    const h = createHarness();
    const out = await h.deliver({ spool: false });
    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
    expect(h.double.requests.map((request) => request.route)).toEqual(['finalize']);
    const body = h.double.finalizes[0]?.body;
    expect(body).toEqual({
      producer_id: claim.producerId,
      shard: claim.shard,
      last_sequence: 0,
      count: 0,
      manifest_hash: claim.manifestHash,
    });
  });

  it('deliverJob_RefusedJob_SendsFinalizeOnlyWithoutEvents', async () => {
    const h = createHarness();
    const foreignId = randomUUID();
    await h.seed([eventLine({ sequence: 1, eventId: foreignId })]);
    const out = await h.deliver({ result: { kind: 'refused', reason: 'jobspec_invalid' } });
    expect(out).toEqual({ end: { reason: 'jobspec_invalid' }, kept: false });
    expect(h.double.requests.map((request) => request.route)).toEqual(['finalize']);
    expect(h.double.events).toEqual([]);
    expect(h.double.requests.some((request) => request.body.includes(foreignId))).toBe(false);
    expect(h.double.finalizes[0]?.body).toMatchObject({
      stopped_by: 'setup_error',
      last_sequence: 0,
      count: 0,
    });
  });

  it('deliverJob_StaleLeaseOnEvents_SendsNothingAfterConflict', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 }), eventLine({ sequence: 2 })]);
    h.double.script('events', { kind: 'status', status: 409, code: 'stale_lease' });
    const out = await h.deliver();
    expect(out.end).toEqual({ silent: true });
    expect(h.double.requests.map((request) => request.route)).toEqual(['events']);
    expect(h.double.finalizes).toEqual([]);
    expect(h.double.events).toEqual([]);
  });

  it('deliverJob_StaleLeaseOnFinalize_SendsNothingAfterConflict', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 }), eventLine({ sequence: 2 })]);
    h.double.script('finalize', { kind: 'status', status: 409, code: 'stale_lease' });
    const out = await h.deliver();
    expect(out.end).toEqual({ silent: true });
    expect(h.double.requests.map((request) => request.route)).toEqual(['events', 'finalize']);
    expect(h.double.stored.size).toBe(2);
    expect(h.double.finalizes).toEqual([]);
  });

  it('deliverJob_TransientAnswers_EachEventStoredExactlyOnce', async () => {
    const h = createHarness();
    const firstId = randomUUID();
    const secondId = randomUUID();
    const ids = [firstId, secondId];
    await h.seed([
      eventLine({ sequence: 1, eventId: firstId }),
      eventLine({ sequence: 2, eventId: secondId }),
    ]);
    h.double.script(
      'events',
      {
        kind: 'status',
        status: 429,
        code: 'rate_limited',
        retryable: true,
        headers: { 'retry-after': '1' },
      },
      { kind: 'status', status: 503, code: 'unavailable', retryable: true },
      { kind: 'cut', after: true },
      { kind: 'cut' },
    );

    const out = await h.deliver();

    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
    expect(h.double.requests.map((request) => request.route)).toEqual([
      'events',
      'events',
      'events',
      'events',
      'events',
      'finalize',
    ]);
    expect(ids.map((id) => h.double.stored.get(id))).toEqual([1, 1]);
    expect(
      ids.map((id) => h.double.events.filter((event) => event['event_id'] === id).length),
    ).toEqual([1, 1]);
    expect(h.clock.sleeps[0]).toBe(1000);
    expect(h.double.finalizes[0]?.body).toMatchObject({ last_sequence: 2, count: 2 });
  });

  it('deliverJob_UnauthorizedEventsAnswer_RefreshesTheTokenAndRetries', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 })]);
    h.double.script('events', { kind: 'status', status: 401, code: 'unauthorized' });
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
    expect(h.double.refusedCalls()).toBe(1);
    expect(h.double.requests.map((request) => request.headers['authorization'])).toEqual([
      'Bearer tk-0',
      'Bearer tk-1',
      'Bearer tk-1',
    ]);
    expect(h.double.stored.size).toBe(1);
  });

  it('deliverJob_RefusedEventsRequest_EndsRunnerErrorWithKeptEvents', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 })]);
    h.double.script('events', { kind: 'status', status: 422, code: 'event_invalid' });
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: true });
    expect(h.double.requests.map((request) => request.route)).toEqual(['events']);
    expect(h.double.finalizes).toEqual([]);
  });

  it('deliverJob_TransientFailuresUntilDeadline_IsSilentWithKeptEvents', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 })]);
    h.double.script(
      'events',
      ...Array.from({ length: 12 }, () => ({
        kind: 'status' as const,
        status: 503,
        code: 'unavailable',
        retryable: true,
      })),
    );
    const out = await h.deliver({ deadlineMs: 1200 });
    expect(out).toEqual({ end: { silent: true }, kept: true });
    expect(h.double.finalizes).toEqual([]);
    expect(h.double.stored.size).toBe(0);
  });

  it.each(['events', 'finalize'] as const)(
    'deliverJob_TokenExchangeFailsAfter401On$0_RetriesAndCompletes',
    async (route) => {
      const h = createHarness();
      await h.seed([eventLine({ sequence: 1 })]);
      h.double.script(route, { kind: 'status', status: 401, code: 'unauthorized' });
      const bearer = h.double.server.bearer;
      let failures = 1;
      const out = await h.deliver({
        server: {
          ...h.double.server,
          bearer: {
            ...bearer,
            token: () => {
              if (h.double.refusedCalls() > 0 && failures > 0) {
                failures -= 1;
                return Promise.reject(new CliError('down', { code: 'sign_in_unavailable' }));
              }
              return bearer.token();
            },
          },
        },
      });
      expect(failures).toBe(0);
      expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
      expect(h.double.finalizes).toHaveLength(1);
      expect(h.double.stored.size).toBe(1);
    },
  );

  it.each([
    { exitCode: 0, reason: 'completed', stoppedBy: undefined },
    { exitCode: 1, reason: 'setup_failed', stoppedBy: 'setup_error' },
  ])(
    'deliverJob_TestPassedOnRetryExit$exitCode, ends $reason',
    async ({ exitCode, reason, stoppedBy }) => {
      const h = createHarness();
      await h.seed([
        eventLine({ sequence: 1, type: 'test.started' }),
        eventLine({ sequence: 2, type: 'test.finished', status: 'failed' }),
        eventLine({ sequence: 3, type: 'test.started', attemptNo: 2 }),
        eventLine({ sequence: 4, type: 'test.finished', attemptNo: 2, status: 'passed' }),
      ]);
      const out = await h.deliver({ result: { kind: 'finished', exitCode } });
      expect(out).toEqual({ end: { reason }, kept: false });
      expect(h.double.finalizes[0]?.body['stopped_by']).toBe(stoppedBy);
    },
  );

  it('deliverJob_OutboundCopyCannotBeWritten_ClosesTheShardWithSetupError', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 })]);
    const append = vi
      .spyOn(ProducerSpool.prototype, 'append')
      .mockRejectedValueOnce(new CliError('full', { code: 'spool_cap_exceeded' }));
    const out = await h.deliver();
    append.mockRestore();
    expect(out).toEqual({ end: { reason: 'runner_error' }, kept: false });
    expect(h.double.events).toEqual([]);
    expect(h.double.finalizes[0]?.body['stopped_by']).toBe('setup_error');
  });

  it('deliverJob_NonZeroExitWithoutTestResult_SendsStoppedBySetupError', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 })]);
    const out = await h.deliver({ result: { kind: 'finished', exitCode: 1 } });
    expect(out).toEqual({ end: { reason: 'setup_failed' }, kept: false });
    expect(h.double.finalizes[0]?.body['stopped_by']).toBe('setup_error');
  });

  it('deliverJob_FailedTest_ReportsTestsFailedWithoutStoppedBy', async () => {
    const h = createHarness();
    await h.seed([
      eventLine({ sequence: 1, type: 'test.started' }),
      eventLine({ sequence: 2, type: 'test.finished', status: 'failed' }),
    ]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'tests_failed' }, kept: false });
    expect(h.double.finalizes[0]?.body).not.toHaveProperty('stopped_by');
  });

  it('deliverJob_UnfinishedTest_ReportsTestsFailed', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1, type: 'test.started' })]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'tests_failed' }, kept: false });
  });

  it('deliverJob_ExpectedFailurePassed_ReportsTestsFailed', async () => {
    const h = createHarness();
    await h.seed([
      eventLine({ sequence: 1, type: 'test.started' }),
      eventLine({ sequence: 2, type: 'test.finished', status: 'passed', ext: { xfail: true } }),
    ]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'tests_failed' }, kept: false });
  });

  it('deliverJob_ExpectedFailureFailed_ReportsCompleted', async () => {
    const h = createHarness();
    await h.seed([
      eventLine({ sequence: 1, type: 'test.started' }),
      eventLine({ sequence: 2, type: 'test.finished', status: 'failed', ext: { xfail: true } }),
    ]);
    const out = await h.deliver();
    expect(out).toEqual({ end: { reason: 'completed' }, kept: false });
  });

  it('deliverJob_ArtifactViolations_ReportsArtifactPolicy', async () => {
    const h = createHarness();
    await h.seed([
      eventLine({ sequence: 1, type: 'test.started' }),
      eventLine({ sequence: 2, type: 'test.finished', status: 'passed' }),
    ]);
    const out = await h.deliver({ collection: { artifacts: new Map(), violations: 1 } });
    expect(out).toEqual({ end: { reason: 'artifact_policy' }, kept: false });
    expect(h.double.finalizes[0]?.body).not.toHaveProperty('stopped_by');
  });

  it('deliverJob_AbortedResult_SendsNoRequest', async () => {
    const h = createHarness();
    await h.seed([eventLine({ sequence: 1 })]);
    const out = await h.deliver({ result: { kind: 'aborted' } });
    expect(out).toEqual({ end: { silent: true }, kept: false });
    expect(h.double.requests).toEqual([]);
  });
});
