// What one run plans and what its producers send. Each result is a test.started plus a
// test.finished for one (execution, attempt_no) of the producer's own shard.
import { computeExecutionKey, normalizeVariant } from '@evidgate/variant';

import type { SpoolEvent } from '@evidgate/cli/shared';

import { Refusal } from './errors.js';
import type { Tenant } from './fixture.js';

/** The server's case-attempt cap (`attempt_no` 1..100). */
export const maxAttemptNo = 100;
/** The default manifest variant cap and the schema's target env cap. */
const maxVariants = 20;
const maxTargetEnvs = 32;

export interface ProducerPlan {
  /** The server pre-registers slot `shard-<n>` for manifest shard n. */
  readonly producerId: string;
  readonly shard: number;
  readonly executionKeys: readonly string[];
  readonly results: number;
}

export interface RunPlan {
  readonly manifest: Uint8Array;
  readonly producers: readonly ProducerPlan[];
}

/** `parts` shares of `total` differing by at most one, the larger ones first. */
export function splitEvenly(total: number, parts: number): number[] {
  const base = Math.floor(total / parts);
  return Array.from({ length: parts }, (_, index) => base + (index < total % parts ? 1 : 0));
}

/**
 * The widest variant x target-env matrix that fits `results`: every planned execution gets at
 * least one result and attempt numbers stay as low as the caps allow.
 */
export function matrixShape(results: number): { variants: number; envs: number } {
  let best = { variants: 1, envs: 1 };
  for (let envs = 1; envs <= maxTargetEnvs; envs += 1) {
    const variants = Math.min(maxVariants, Math.floor(results / envs));
    if (variants * envs > best.variants * best.envs) {
      best = { variants, envs };
    }
  }
  return best;
}

function targetEnvName(base: string, index: number): string {
  if (index === 0) {
    return base;
  }
  const suffix = `-${index + 1}`;
  return `${base.slice(0, 64 - suffix.length)}${suffix}`;
}

interface Execution {
  readonly params: Readonly<Record<string, string>>;
  readonly targetEnv: string;
  readonly key: string;
}

function executionsOf(tenant: Tenant, results: number): Execution[] {
  const shape = matrixShape(results);
  const executions: Execution[] = [];
  for (let variant = 0; variant < shape.variants; variant += 1) {
    const params = { load: `v${variant + 1}` };
    const normalized = normalizeVariant(params);
    if (!normalized.ok) {
      throw new Refusal('the generated variant parameters were refused');
    }
    for (let env = 0; env < shape.envs; env += 1) {
      const targetEnv = targetEnvName(tenant.targetEnv, env);
      const key = computeExecutionKey(tenant.caseId, normalized.hash, targetEnv);
      executions.push({ params, targetEnv, key });
    }
  }
  return executions;
}

/** One shard (and one producer) per entry of `results`, over a contiguous slice of executions. */
export function planRun(tenant: Tenant, results: readonly number[]): RunPlan {
  const total = results.reduce((sum, value) => sum + value, 0);
  const executions = executionsOf(tenant, total);
  if (executions.length < results.length || results.includes(0)) {
    throw new Refusal(`${tenant.name} has too few events for its ${results.length} producers`);
  }
  const sizes = splitEvenly(executions.length, results.length);
  let from = 0;
  const producers: ProducerPlan[] = [];
  const ranges = sizes.map((size, index) => {
    const slice = executions.slice(from, from + size);
    const range = { shard_id: `shard-${index + 1}`, from_index: from, to_index: from + size };
    from += size;
    const own = results[index] ?? 0;
    if (own > size * maxAttemptNo) {
      throw new Refusal(`${tenant.name} needs more than ${maxAttemptNo} attempts per execution`);
    }
    producers.push({
      producerId: range.shard_id,
      shard: index + 1,
      executionKeys: slice.map((execution) => execution.key),
      results: own,
    });
    return range;
  });
  return { manifest: manifestBytes(tenant, executions, ranges), producers };
}

function manifestBytes(
  tenant: Tenant,
  executions: readonly Execution[],
  shards: readonly { shard_id: string; from_index: number; to_index: number }[],
): Uint8Array {
  const targetEnvs = [...new Set(executions.map((execution) => execution.targetEnv))];
  const variants = new Map(
    executions.map((execution) => [execution.params['load'], execution.params]),
  );
  return Buffer.from(
    JSON.stringify({
      schema_version: 1,
      suite_revision_id: tenant.suiteRevisionId,
      environment_revision_id: tenant.environmentRevisionId,
      planned_executions: executions.map((execution) => ({
        case_revision_id: tenant.caseRevisionId,
        variant: { params: execution.params },
        target_env: execution.targetEnv,
      })),
      matrix: {
        case_revision_ids: [tenant.caseRevisionId],
        variants: [...variants.values()].map((params) => ({ params })),
        target_envs: targetEnvs,
      },
      shard_plan: { shards },
      env_needs: { target_envs: targetEnvs.map((target_env) => ({ target_env })) },
    }),
  );
}

/**
 * The first `count` envelope lines of a producer, sequence 1 onwards: started and finished
 * alternate, walking its executions and raising `attempt_no` on each full round.
 */
export function eventLines(
  producer: ProducerPlan,
  uuid: () => string,
  occurredAt: string,
  count: number = producer.results * 2,
): SpoolEvent[] {
  const { executionKeys } = producer;
  return Array.from({ length: count }, (_, index) => {
    const result = Math.floor(index / 2);
    const finished = index % 2 === 1;
    const eventId = uuid();
    const sequence = index + 1;
    const line = JSON.stringify({
      schema_version: 1,
      event_id: eventId,
      producer_id: producer.producerId,
      sequence,
      execution_key: executionKeys[result % executionKeys.length],
      attempt_no: Math.floor(result / executionKeys.length) + 1,
      type: finished ? 'test.finished' : 'test.started',
      occurred_at: occurredAt,
      ...(finished ? { status: 'passed', duration_ms: 1200 } : {}),
    });
    const lineBytes = Buffer.byteLength(line, 'utf8') + 1;
    return { sequence, eventId, line, lineBytes, chunk: 'generated', lineNumber: sequence };
  });
}
