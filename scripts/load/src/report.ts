// The burst result (the file another step reads), its percentiles and the pass verdict.
export interface BatchRecord {
  readonly tenant: string;
  readonly runId: string;
  readonly producerId: string;
  readonly plannedAtMs: number;
  readonly latencyMs: number;
  readonly events: number;
  readonly outcome: string;
  readonly attempts: number;
}

export interface ProducerRecord {
  readonly producerId: string;
  readonly events: number;
  readonly accepted: number;
  readonly duplicates: number;
  readonly finalizeStatus: number | null;
}

export interface TenantRecord {
  readonly name: string;
  readonly runs: readonly {
    readonly runId: string;
    readonly plannedResults: number;
    readonly producers: readonly ProducerRecord[];
  }[];
}

export interface BurstResult {
  readonly startedAt: string;
  readonly endedAt: string;
  readonly windowSeconds: number;
  readonly batchSize: number;
  readonly plannedEvents: number;
  readonly accepted: number;
  readonly duplicates: number;
  /** Events of the batches that were never acknowledged, by code. */
  readonly rejectedByCode: Readonly<Record<string, number>>;
  /** Events POST attempts by status, `transport` when no answer came. */
  readonly httpStatus: Readonly<Record<string, number>>;
  readonly latencyMs: {
    readonly p50: number;
    readonly p95: number;
    readonly p99: number;
    readonly max: number;
  };
  readonly achievedEventsPerSecond: number;
  readonly tenants: readonly TenantRecord[];
  readonly batches: readonly BatchRecord[];
}

/** Nearest-rank percentile of an ascending list; 0 for an empty one. */
export function percentile(sorted: readonly number[], rank: number): number {
  const index = Math.ceil((rank / 100) * sorted.length) - 1;
  return sorted[Math.max(index, 0)] ?? 0;
}

export function latencyStats(latencies: readonly number[]): BurstResult['latencyMs'] {
  const sorted = [...latencies].sort((a, b) => a - b);
  return {
    p50: percentile(sorted, 50),
    p95: percentile(sorted, 95),
    p99: percentile(sorted, 99),
    max: sorted.at(-1) ?? 0,
  };
}

/** Events neither stored nor already stored when the run ended. */
export function lostEvents(result: BurstResult): number {
  return result.plannedEvents - result.accepted - result.duplicates;
}

export function burstFailed(result: BurstResult, serverErrors: number): boolean {
  const unfinalized = result.tenants.some((tenant) =>
    tenant.runs.some((run) => run.producers.some((producer) => producer.finalizeStatus !== 202)),
  );
  return serverErrors > 0 || lostEvents(result) !== 0 || unfinalized;
}

/** What went wrong after setup, each line naming its step and tenant. */
export function failureLines(result: BurstResult): string[] {
  const refused = new Map<string, number>();
  const unacked = new Set<string>();
  for (const batch of result.batches) {
    if (batch.outcome !== 'accepted' && batch.outcome !== 'duplicate') {
      const key = `events (tenant ${batch.tenant}): ${batch.outcome}`;
      refused.set(key, (refused.get(key) ?? 0) + batch.events);
      unacked.add(`${batch.runId}/${batch.producerId}`);
    }
  }
  const unfinalized = result.tenants.flatMap((tenant) =>
    tenant.runs.flatMap((run) =>
      run.producers
        .filter((p) => p.finalizeStatus !== 202 && !unacked.has(`${run.runId}/${p.producerId}`))
        .map((p) => {
          const answer = p.finalizeStatus === null ? 'no answer' : `HTTP ${p.finalizeStatus}`;
          return `finalize (tenant ${tenant.name}): ${p.producerId}, ${answer}`;
        }),
    ),
  );
  return [...[...refused].map(([key, events]) => `${key}, ${events} events`), ...unfinalized];
}

export function summaryLine(result: BurstResult, serverErrors: number): string {
  const { p50, p95, p99, max } = result.latencyMs;
  return (
    `${burstFailed(result, serverErrors) ? 'FAIL' : 'OK'} burst: ` +
    `${result.accepted}/${result.plannedEvents} accepted, ${result.duplicates} duplicate, ` +
    `${lostEvents(result)} lost, ${serverErrors} 5xx, ${result.achievedEventsPerSecond} events/s, ` +
    `latency ms p50=${p50} p95=${p95} p99=${p99} max=${max}`
  );
}
