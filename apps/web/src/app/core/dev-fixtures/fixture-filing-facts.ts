// Resolving a filing source against what the fixtures actually know: a manual result from the
// manual-run scenario's live state, or an attempt from the seeded run-attempts corpus. A source
// the fixtures do not know (or a superseded/not-failed one) is reported as its own outcome so the
// filing scenario answers 404 or 422 like the server does.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import runAttempts from '../../../../../../fixtures/web-api/run-attempts/input.json';
import type { TrackerIssueSourceDto } from '@evidgate/sdk';
import type { ManualResultFacts } from './fixture-manual-run-facts';
import type { FilingSourceFacts } from './fixture-filing-content';

/** One row of the seeded run-attempts corpus, as its `input.json` types it. */
export type AttemptRow = (typeof runAttempts.body.items)[number];

export type SourceResolution =
  | { readonly ok: true; readonly sourceKey: string; readonly facts: FilingSourceFacts }
  | { readonly ok: false; readonly reason: 'not_found' | 'not_failed' | 'superseded' };

export interface FilingSourceDeps {
  /** The manual-run scenario's live lookup of one result. */
  manualResult(resultId: string): ManualResultFacts | null;
  /** The run-attempts corpus rows the fixture seeds; the imported corpus by default. */
  attempts?: readonly AttemptRow[];
}

const ATTEMPT_FAILED: Readonly<Record<string, true>> = {
  failed: true,
  timed_out: true,
  error: true,
};

/** The canonical key of a source: one connection files one failed source once. */
export function sourceKeyOf(source: TrackerIssueSourceDto): string | null {
  const manual = source.manual_result_id ?? null;
  if (manual !== null) return `manual:${manual}`;
  const run = source.run_id ?? null;
  const key = source.execution_key ?? null;
  const attempt = source.attempt_no ?? null;
  if (run === null || run === '' || key === null || key === '' || attempt === null) return null;
  return `attempt:${run}:${key}:${attempt}`;
}

function manualSource(id: string, deps: FilingSourceDeps): SourceResolution {
  const facts = deps.manualResult(id);
  if (facts === null) return { ok: false, reason: 'not_found' };
  if (facts.standing === 'not_failed') return { ok: false, reason: 'not_failed' };
  if (facts.standing === 'failed_superseded') return { ok: false, reason: 'superseded' };
  return {
    ok: true,
    sourceKey: `manual:${id}`,
    facts: {
      sourceKind: 'manual_result',
      sourceKey: `manual:${id}`,
      title: facts.caseTitle,
      reference: facts.caseCode,
      runName: facts.runName,
      buildLabel: facts.buildLabel,
      steps: facts.steps,
      expected: facts.expected,
      actual: facts.note ?? 'The manual result was recorded as failed.',
      environment: `Manual run ${facts.runId}`,
    },
  };
}

function attemptSource(
  runId: string,
  executionKey: string,
  attemptNo: number,
  deps: FilingSourceDeps,
): SourceResolution {
  const rows = deps.attempts ?? runAttempts.body.items;
  const row = rows.find(
    (candidate) => candidate.execution_key === executionKey && candidate.attempt_no === attemptNo,
  );
  if (row === undefined || runId === '') return { ok: false, reason: 'not_found' };
  if (ATTEMPT_FAILED[row.normalized_status] !== true) {
    const hasFailures = rows.some(
      (candidate) =>
        candidate.execution_key === executionKey &&
        ATTEMPT_FAILED[candidate.normalized_status] === true,
    );
    return { ok: false, reason: hasFailures ? 'superseded' : 'not_failed' };
  }
  const shortKey = executionKey.slice(0, 8);
  return {
    ok: true,
    sourceKey: `attempt:${runId}:${executionKey}:${attemptNo}`,
    facts: {
      sourceKind: 'attempt',
      sourceKey: `attempt:${runId}:${executionKey}:${attemptNo}`,
      title: `Case ${shortKey} attempt ${attemptNo}: ${row.normalized_status}`,
      reference: `${shortKey} attempt ${attemptNo}`,
      runName: `Run ${runId}`,
      buildLabel: 'storefront 2026.12.1-rc2',
      steps: [],
      expected: 'The automated execution passes.',
      actual:
        `Attempt ${attemptNo} ended ${row.normalized_status} (raw status ${row.raw_status})` +
        ` after ${row.duration_ms} ms.`,
      environment: `Automated run ${runId}`,
    },
  };
}

/** Resolves the request's source; a source naming both or neither shape is `not_found`. */
export function resolveFilingSource(
  source: TrackerIssueSourceDto,
  deps: FilingSourceDeps,
): SourceResolution {
  const manual = source.manual_result_id ?? null;
  if (manual !== null) return manualSource(manual, deps);
  const run = source.run_id ?? null;
  const key = source.execution_key ?? null;
  const attempt = source.attempt_no ?? null;
  if (run === null || key === null || attempt === null) return { ok: false, reason: 'not_found' };
  return attemptSource(run, key, attempt, deps);
}
