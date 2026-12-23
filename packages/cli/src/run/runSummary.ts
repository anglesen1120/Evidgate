// The one-line result of a local run, counted from the spooled events rather than from
// Playwright's own output, so a resumed run reports the same numbers.
export interface RunCounts {
  /** Every spooled event of the producer. */
  readonly events: number;
  /** Executions with at least one finished attempt. */
  readonly tests: number;
  /** Their last attempt passed. */
  readonly passed: number;
  /** Their last attempt failed, timed out or errored. */
  readonly failed: number;
  readonly artifacts: number;
}

export interface RunReport extends RunCounts {
  readonly runId: string;
  readonly duplicates: number;
  readonly resumed: boolean;
  /** Executions this run declares, and the members of the whole suite revision. */
  readonly selected: number;
  readonly planned: number;
}

const failedStatuses: Readonly<Record<string, true>> = {
  failed: true,
  timed_out: true,
  error: true,
};

interface Attempt {
  readonly attemptNo: number;
  readonly status: unknown;
}

/** Counts one producer's spool. */
export async function countRun(
  events: AsyncIterable<{ readonly line: string }>,
): Promise<RunCounts> {
  const last = new Map<string, Attempt>();
  const artifacts = new Set<unknown>();
  let total = 0;
  for await (const { line } of events) {
    total += 1;
    const event: unknown = JSON.parse(line);
    if (typeof event !== 'object' || event === null) continue;
    const record: Record<string, unknown> = { ...event };
    const { type, execution_key: key, attempt_no: attemptNo, status } = record;
    if (type !== 'test.finished' || typeof key !== 'string' || typeof attemptNo !== 'number') {
      continue;
    }
    if (Array.isArray(record['artifact_ids'])) {
      for (const id of record['artifact_ids']) artifacts.add(id);
    }
    const known = last.get(key);
    if (known === undefined || attemptNo >= known.attemptNo) last.set(key, { attemptNo, status });
  }
  let passed = 0;
  let failed = 0;
  for (const { status } of last.values()) {
    if (status === 'passed') passed += 1;
    else if (typeof status === 'string' && Object.hasOwn(failedStatuses, status)) failed += 1;
  }
  return { events: total, tests: last.size, passed, failed, artifacts: artifacts.size };
}

/** The result on stdout. A local run carries no CI ref, so it says where it came from. */
export function formatRunReport(report: RunReport, json: boolean): string {
  const { runId, tests, passed, failed, events, duplicates, artifacts, resumed } = report;
  const { selected, planned } = report;
  const subset = selected < planned;
  if (json) {
    return `${JSON.stringify({
      run_id: runId,
      tests,
      passed,
      failed,
      events,
      duplicates,
      artifacts,
      origin: 'local',
      resumed,
      selected,
      planned,
      subset,
    })}\n`;
  }
  return (
    `evidgate: ${resumed ? 'resumed ' : ''}run ${runId} tests=${tests} passed=${passed} ` +
    `failed=${failed} events=${events} duplicates=${duplicates} artifacts=${artifacts} ` +
    `origin=local selected=${selected}/${planned}${subset ? ' (subset)' : ''}\n`
  );
}
