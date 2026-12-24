// Whether the platform's counts agree with the report. Report level only: it never depends on how
// many case pages were read, and a count the producer did not state can never agree with anything.

import type { ReportComparison } from '@evidgate/sdk';

export const COUNT_KINDS = ['tests', 'failures', 'errors', 'skipped'] as const;
export type CountKind = (typeof COUNT_KINDS)[number];

export interface CountRow {
  readonly kind: CountKind;
  /** `null` when the producer stated no number. */
  readonly declared: number | null;
  readonly observed: number;
}

export function countRows({ summary }: Pick<ReportComparison, 'summary'>): CountRow[] {
  return COUNT_KINDS.map((kind) => ({
    kind,
    declared: summary[`declared_${kind}`],
    observed: summary[`observed_${kind}`],
  }));
}

/** A refused report read nothing, so it has no counts to show. */
export function isRefused(comparison: Pick<ReportComparison, 'summary'>): boolean {
  const status = comparison.summary.status;
  return status === 'malformed' || status === 'unsupported';
}

export function matchesReport(
  comparison: Pick<ReportComparison, 'summary' | 'discrepancies' | 'discrepancy_counts'>,
): boolean {
  return (
    comparison.summary.status === 'mapped' &&
    comparison.discrepancies.length === 0 &&
    comparison.discrepancy_counts.length === 0 &&
    countRows(comparison).every((row) => row.declared !== null && row.declared === row.observed)
  );
}
