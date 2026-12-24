// The comparison step's state and the pure rules over it.

import type { ReportComparison, RunReport, RunStateDto } from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';
import type { KeysetRefusals } from '../../../shared/keyset-walk';
import { isTerminalRun } from '../sample-run/sample-run.store';

export const REPORT_PAGE_SIZE = 20;
export const CASE_PAGE_SIZE = 100;

export type ComparisonCase = ReportComparison['cases'][number];

export interface ComparisonState {
  readonly reportId: string;
  readonly status: 'loading' | 'ready' | 'error';
  /** The first page's answer; its counts and codes are the whole report's. */
  readonly body: ReportComparison | null;
  readonly cases: readonly ComparisonCase[];
  readonly nextCursor: string | null;
  readonly capped: boolean;
  readonly loadingMore: boolean;
  readonly error: ApiError | null;
}

export interface ReportCompareState {
  readonly projectId: string | null;
  readonly phase: 'loading' | 'ready' | 'failed';
  readonly loadError: ApiError | null;
  readonly run: RunStateDto | null;
  readonly reports: readonly RunReport[];
  readonly reportsCursor: string | null;
  readonly reportsCapped: boolean;
  readonly loadingReports: boolean;
  readonly reportsError: ApiError | null;
  /** The list just grew by an older page the visitor asked for. */
  readonly olderLoaded: boolean;
  /** `null` follows the newest report. */
  readonly chosenId: string | null;
  readonly comparison: ComparisonState | null;
  readonly pollError: ApiError | null;
  readonly stopped: boolean;
  readonly check: 'none' | 'busy' | 'done';
}

export const NO_REPORTS = {
  reports: [],
  reportsCursor: null,
  reportsCapped: false,
  loadingReports: false,
  reportsError: null,
  olderLoaded: false,
  chosenId: null,
  comparison: null,
} as const;

export const EMPTY_STATE: ReportCompareState = {
  projectId: null,
  phase: 'loading',
  loadError: null,
  run: null,
  pollError: null,
  stopped: false,
  check: 'none',
  ...NO_REPORTS,
};

/**
 * The run's results are recorded as evidence. A late report or a queued parse can still arrive, so
 * this only picks the wording; reading goes on for the whole cadence window.
 */
export function isSettledRun(run: RunStateDto | null): boolean {
  return isTerminalRun(run) && run?.current_evidence_revision_id !== null;
}

function stalled(code: string): ApiError {
  return {
    kind: 'unexpected',
    status: 0,
    code,
    message: $localize`:@@onboarding.compare.paging-stopped:The server sent the same page again, so loading more stopped.`,
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
  };
}

export const PAGE_REFUSALS: KeysetRefusals = {
  cursorRepeated: stalled('cursor_repeated'),
  pageWithoutNewRows: stalled('page_without_new_rows'),
};
