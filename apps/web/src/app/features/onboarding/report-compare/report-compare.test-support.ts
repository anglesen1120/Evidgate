import type { ReportComparison, RunReport } from '@evidgate/sdk';

export const REPORT: RunReport = {
  report_id: 'rep-1',
  raw_report_artifact_id: 'art-1',
  producer_kind: 'pytest-junit',
  parser_id: 'junit',
  parser_version: '1',
  outcome: 'mapped',
  reason: null,
  reprocessed: false,
  created_at: '2026-12-01T10:00:00Z',
};

/** A report the platform counted exactly as its producer stated. */
export function comparison(
  overrides: Partial<ReportComparison> = {},
  summary: Partial<ReportComparison['summary']> = {},
): ReportComparison {
  return {
    report_id: REPORT.report_id,
    run_id: 'run-1',
    raw_report_artifact_id: REPORT.raw_report_artifact_id,
    producer_kind: REPORT.producer_kind,
    parser_id: 'junit',
    parser_version: '1',
    reason: null,
    discrepancies: [],
    discrepancy_counts: [],
    summary: {
      declared_tests: 2,
      declared_failures: 1,
      declared_errors: 0,
      declared_skipped: 0,
      observed_tests: 2,
      observed_failures: 1,
      observed_errors: 0,
      observed_skipped: 0,
      status: 'mapped',
      ...summary,
    },
    cases: [
      { case_ref: 'case-1', declared_status: 'passed', observed_events: 1, discrepancies: [] },
      { case_ref: 'case-2', declared_status: 'failed', observed_events: 1, discrepancies: [] },
    ],
    next_cursor: null,
    ...overrides,
  };
}

/** As the wire delivers it: a later server may send words the generated unions do not list. */
export function fromWire(body: Readonly<Record<string, unknown>>): ReportComparison {
  return Object.assign(comparison(), body);
}
