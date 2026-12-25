// The upload half of collection: sensitivity follows the job's secrets and policy, an
// unconfirmed raise sends no bytes, and a lost lease or the deadline stops the loop.
import { describe, expect, it } from 'vitest';

import { collectArtifacts } from './collect.js';
import { createWorld, errorResponse, uploadUrlAnswer } from './collect.testing.js';
import type { CollectWorld } from './collect.testing.js';

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

async function twoTraceRequests(world: CollectWorld): Promise<[string, string]> {
  const first = await world.writeCheckout('test-results/a.zip', 'trace-bytes');
  const second = await world.writeCheckout('test-results/b.zip', 'trace-bytes');
  const firstPlaceholder = await world.request(first, { kind: 'trace' }, 'a.json');
  const secondPlaceholder = await world.request(second, { kind: 'trace' }, 'b.json');
  return [firstPlaceholder, secondPlaceholder];
}

describe('collectArtifacts upload behaviour', () => {
  it('sends_the_sensitivity_member_for_a_job_that_holds_secrets', async () => {
    const world = await createWorld({ holdsSecrets: true });
    const container = await world.writeCheckout('test-results/trace.zip', 'trace-bytes');
    const placeholder = await world.request(container, { kind: 'trace' });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toHaveProperty('artifactId');
    const [mint] = world.server.calls;
    expect(mint?.json).toMatchObject({ kind: 'trace', sensitivity: 'sensitive' });
    expect(world.server.calls.map((call) => call.method)).toEqual(['POST', 'PUT', 'POST']);
  });

  it('sends_the_sensitivity_member_under_a_sensitive_policy', async () => {
    const world = await createWorld({ defaultSensitivity: 'sensitive' });
    const container = await world.writeCheckout('test-results/trace.zip', 'trace-bytes');
    const placeholder = await world.request(container, { kind: 'trace' });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toHaveProperty('artifactId');
    const [mint] = world.server.calls;
    expect(mint?.json).toMatchObject({ sensitivity: 'sensitive' });
  });

  it('sends_no_bytes_and_one_log_when_the_server_does_not_confirm_sensitivity', async () => {
    const world = await createWorld({ holdsSecrets: true });
    const [firstPlaceholder, secondPlaceholder] = await twoTraceRequests(world);
    world.server.override((call) => {
      if (!call.url.endsWith('/artifacts/upload-url')) return undefined;
      const body = (call.json ?? {}) as Record<string, unknown>;
      // A server that ignores the raise answers the normal classification.
      return json(
        201,
        uploadUrlAnswer({
          bytes: Number(body['bytes']),
          sensitivity: 'normal',
          ...(typeof body['sha256'] === 'string' ? { sha256: body['sha256'] } : {}),
        }),
      );
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(firstPlaceholder)).toEqual({
      skipped: 'sensitivity_unconfirmed',
    });
    expect(collection.artifacts.get(secondPlaceholder)).toEqual({
      skipped: 'sensitivity_unconfirmed',
    });
    expect(world.server.calls.filter((call) => call.method === 'PUT')).toEqual([]);
    expect(world.server.calls.filter((call) => call.url.endsWith('/complete'))).toEqual([]);
    const unconfirmed = world.logWithCode('sensitivity_unconfirmed');
    expect(unconfirmed).toHaveLength(1);
    expect(unconfirmed[0]).toEqual(
      expect.objectContaining({
        event: 'attachment_sensitivity_unconfirmed',
        code: 'sensitivity_unconfirmed',
      }),
    );
  });

  it('stops_after_a_stale_lease_answer_on_upload_url', async () => {
    const world = await createWorld();
    const [firstPlaceholder, secondPlaceholder] = await twoTraceRequests(world);
    world.server.override((call) =>
      call.url.endsWith('/artifacts/upload-url') ? errorResponse(409, 'stale_lease') : undefined,
    );

    const collection = await collectArtifacts(world.input());

    expect(world.gate.stale).toBe(true);
    expect(world.server.calls).toHaveLength(1);
    expect(world.server.calls[0]?.url).toContain('/artifacts/upload-url');
    expect(collection.artifacts.get(firstPlaceholder)).toEqual({ skipped: 'stale_lease' });
    expect(collection.artifacts.get(secondPlaceholder)).toEqual({ skipped: 'stale_lease' });
    expect(world.logNamed('attachment_collect_stopped')).toEqual([
      expect.objectContaining({
        event: 'attachment_collect_stopped',
        code: 'stale_lease',
        count: 1,
      }),
    ]);
  });

  it('stops_after_a_stale_lease_answer_on_complete', async () => {
    const world = await createWorld();
    const [firstPlaceholder, secondPlaceholder] = await twoTraceRequests(world);
    world.server.override((call) =>
      call.url.endsWith('/complete') ? errorResponse(409, 'stale_lease') : undefined,
    );

    const collection = await collectArtifacts(world.input());

    expect(world.gate.stale).toBe(true);
    expect(world.server.calls.map((call) => call.method)).toEqual(['POST', 'PUT', 'POST']);
    expect(
      world.server.calls.filter((call) => call.url.endsWith('/artifacts/upload-url')),
    ).toHaveLength(1);
    expect(collection.artifacts.get(firstPlaceholder)).toEqual({ skipped: 'stale_lease' });
    expect(collection.artifacts.get(secondPlaceholder)).toEqual({ skipped: 'stale_lease' });
    expect(world.logNamed('attachment_collect_stopped')).toEqual([
      expect.objectContaining({
        event: 'attachment_collect_stopped',
        code: 'stale_lease',
        count: 1,
      }),
    ]);
  });

  it('stops_at_the_deadline_without_sending', async () => {
    const world = await createWorld();
    const [firstPlaceholder, secondPlaceholder] = await twoTraceRequests(world);

    const collection = await collectArtifacts(world.input({ deadline: world.clock.elapsed() }));

    expect(world.server.calls).toEqual([]);
    expect(collection.artifacts.get(firstPlaceholder)).toEqual({ skipped: 'collect_deadline' });
    expect(collection.artifacts.get(secondPlaceholder)).toEqual({ skipped: 'collect_deadline' });
    expect(world.logNamed('attachment_collect_stopped')[0]).toEqual(
      expect.objectContaining({ code: 'collect_deadline', count: 2 }),
    );
  });

  it('stops_without_sending_when_the_job_signal_is_aborted', async () => {
    const world = await createWorld();
    const [firstPlaceholder, secondPlaceholder] = await twoTraceRequests(world);
    world.controller.abort();

    const collection = await collectArtifacts(world.input());

    expect(world.server.calls).toEqual([]);
    expect(collection.artifacts.get(firstPlaceholder)).toEqual({ skipped: 'delivery_stopped' });
    expect(collection.artifacts.get(secondPlaceholder)).toEqual({ skipped: 'delivery_stopped' });
  });

  it('skips_a_request_whose_run_or_producer_is_not_this_job', async () => {
    const world = await createWorld();
    const container = await world.writeCheckout('test-results/trace.zip', 'trace-bytes');
    const otherRun = await world.request(container, {
      kind: 'trace',
      runId: '00000000-0000-4000-8000-00000000eeee',
    });
    const otherProducer = await world.request(container, {
      kind: 'trace',
      producerId: 'shard-2',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.size).toBe(0);
    expect(collection.artifacts.has(otherRun)).toBe(false);
    expect(collection.artifacts.has(otherProducer)).toBe(false);
    expect(world.server.calls).toEqual([]);
    expect(world.logWithCode('request_other_run')).toHaveLength(1);
    expect(world.logWithCode('request_other_producer')).toHaveLength(1);
  });
});
