import { computeExecutionKey, normalizeVariant } from '@evidgate/variant';
import { describe, expect, it } from 'vitest';

import { runCommand } from './command.js';
import { burstArgs, errorAnswer, harness, ingestTokens, type Harness } from './fakes.testing.js';
import type { BurstResult } from './report.js';

const resultOf = (test: Harness): BurstResult =>
  JSON.parse(test.files.get('result.json') ?? '') as BurstResult;

interface Finalize {
  readonly producer_id: string;
  readonly shard: number;
  readonly last_sequence: number;
  readonly count: number;
}

interface Manifest {
  readonly planned_executions: {
    variant: { params: Record<string, string> };
    target_env: string;
  }[];
  readonly shard_plan: { shards: { from_index: number; to_index: number }[] };
}

/** The keys the server would plan from the uploaded manifest of the tenant with `caseId`. */
function plannedKeys(manifest: Manifest, caseId: string): string[] {
  return manifest.planned_executions.map((execution) => {
    const variant = normalizeVariant(execution.variant.params);
    return computeExecutionKey(caseId, variant.ok ? variant.hash : '', execution.target_env);
  });
}

describe('burst', () => {
  it('sends countable results of planned executions and finalizes every producer', async () => {
    const test = harness();

    await expect(runCommand(burstArgs(4000, 100), test.runtime)).resolves.toBe(0);

    const result = resultOf(test);
    const events = test.server.calls.flatMap((call) => call.events);
    expect(result).toMatchObject({ plannedEvents: 4000, accepted: 4000, duplicates: 0 });
    expect(result.httpStatus).toEqual({ '200': 40 });
    const finished = events.filter((event) => event.type === 'test.finished');
    const results = new Set(finished.map((e) => `${e.execution_key}/${e.attempt_no}`));
    expect(results.size).toBe(2000);
    const runs = result.tenants.flatMap((tenant) => tenant.runs);
    expect(runs.map((run) => run.plannedResults)).toEqual([1500, 500]);
    expect(Math.max(...events.map((event) => event.attempt_no))).toBeLessThanOrEqual(100);
    const caseIds = [
      '00000000-0000-4000-8000-00000000000d',
      '00000000-0000-4000-8000-000000000017',
    ];
    const planned = new Set(
      test.server.manifests.flatMap((m, index) => plannedKeys(m as Manifest, caseIds[index] ?? '')),
    );
    // Exactly the planned executions: an unplanned key is refused, an unsent one never completes.
    expect(new Set(events.map((event) => event.execution_key))).toEqual(planned);
    const finalized = test.server.finalizes.map(({ body }) => body as Finalize);
    expect(finalized.map((b) => [b.producer_id, b.shard, b.last_sequence, b.count])).toEqual([
      ['shard-1', 1, 1000, 1000],
      ['shard-2', 2, 1000, 1000],
      ['shard-3', 3, 1000, 1000],
      ['shard-1', 1, 1000, 1000],
    ]);
  });

  it('keeps the schedule when an answer is slow and measures from the planned time', async () => {
    const test = harness({ hooks: { delay: (index) => (index === 0 ? 20_000 : 0) } });

    await expect(runCommand(burstArgs(600, 100), test.runtime)).resolves.toBe(0);

    // Four producers with two batches each: one send every 7.5 s of the 60 s window.
    expect(test.server.calls.map((call) => call.at)).toEqual(
      [0, 1, 2, 3, 4, 5, 6, 7].map((index) => index * 7500),
    );
    const { batches, latencyMs } = resultOf(test);
    expect(batches.map((batch) => batch.latencyMs)).toEqual([20_000, 0, 0, 0, 0, 0, 0, 0]);
    expect(latencyMs).toMatchObject({ p50: 0, max: 20_000 });
  });

  it('counts a retried 5xx and fails the run although every event arrived', async () => {
    const answer = (_: unknown, index: number) =>
      index === 0 ? errorAnswer(503, 'unavailable') : undefined;
    const test = harness({ hooks: { events: answer } });

    await expect(runCommand(burstArgs(400, 100), test.runtime)).resolves.toBe(1);

    const result = resultOf(test);
    expect(result).toMatchObject({ accepted: 400, httpStatus: { '200': 4, '503': 1 } });
    expect(result.batches.map((batch) => batch.attempts)).toEqual([2, 1, 1, 1]);
  });

  it('reports a refused batch as lost by code and leaves its slot open', async () => {
    const answer = (_: unknown, index: number) =>
      index === 0 ? errorAnswer(403, 'producer_slot_taken') : undefined;
    const test = harness({ hooks: { events: answer } });

    await expect(runCommand(burstArgs(400, 100), test.runtime)).resolves.toBe(1);

    const result = resultOf(test);
    expect(result).toMatchObject({ accepted: 300, rejectedByCode: { producer_slot_taken: 100 } });
    expect(test.server.finalizes).toHaveLength(3);
    expect(test.out.join('')).toContain('FAIL burst: 300/400 accepted');
  });

  it('prints and writes no token, even one the server echoes', async () => {
    const secret = ingestTokens['EVIDGATE_LOAD_TOKEN_1'] ?? '';
    const answer = () => errorAnswer(403, secret, {}, `bad ${secret}`);
    const test = harness({ hooks: { events: answer } });

    await runCommand(burstArgs(400, 100), test.runtime);

    const written = [...test.out, ...test.err, test.files.get('result.json')].join('');
    expect(written).toContain('[REDACTED]');
    expect(written).not.toContain(secret);
    expect(written).not.toContain('run-token-');
  });
});
