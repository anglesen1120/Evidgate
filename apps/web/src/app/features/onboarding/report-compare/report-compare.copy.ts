// What the comparison step says. It compares counts and never says whether tests succeeded.

import type { ReportComparison, RunReport } from '@evidgate/sdk';

import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { countRows, matchesReport, type CountKind } from './report-compare.match';

export const COMPARE_COPY = {
  loading: $localize`:@@onboarding.compare.loading:Loading the report comparison`,
  noRunTitle: $localize`:@@onboarding.compare.no-run-title:No run to compare yet`,
  noRun: $localize`:@@onboarding.compare.no-run:No run is recorded for this project yet, so there is no report to compare. Sending results from CI is optional; you can finish setup without it.`,
  waitingTitle: $localize`:@@onboarding.compare.waiting-title:Waiting for a report`,
  waiting: $localize`:@@onboarding.compare.waiting:The sample run has no report yet. A report appears here after Evidgate has read it.`,
  noReportTitle: $localize`:@@onboarding.compare.no-report-title:No report so far`,
  noReport: $localize`:@@onboarding.compare.no-report:No report has arrived for this run so far. Results can also arrive as test events, without a report file. This does not block setup.`,
  awaitingEvidence: $localize`:@@onboarding.compare.awaiting-evidence:This step completes when Evidgate records evidence for the run. You do not need to do anything.`,
  comparisonFailed: $localize`:@@onboarding.compare.comparison-failed:The comparison of this report could not be read.`,
  checking: $localize`:@@onboarding.sample.checking:This page checks by itself while it is open.`,
  stopped: $localize`:@@onboarding.sample.stopped:This page stopped checking by itself.`,
  checkNow: $localize`:@@onboarding.sample.check-now:Check now`,
  checkingNow: $localize`:@@onboarding.sample.checking-now:Checking…`,
  checked: $localize`:@@onboarding.compare.checked:Checked.`,
  pollFailed: $localize`:@@onboarding.compare.poll-failed:The reports could not be checked. The last answer is still shown.`,
  requestId: $localize`:@@onboarding.sample.request-id:Request ID`,
  runId: $localize`:@@onboarding.sample.run-id:Sample run ID`,
  openRun: $localize`:@@onboarding.sample.open-run:Open this run`,

  reportsTitle: $localize`:@@onboarding.compare.reports-title:Reports of the sample run`,
  reportSelect: $localize`:@@onboarding.compare.report-select:Report`,
  moreReports: $localize`:@@onboarding.compare.more-reports:Load older reports`,
  loadingMoreReports: $localize`:@@onboarding.compare.loading-more-reports:Loading older reports`,
  reportsCapped: $localize`:@@onboarding.compare.reports-capped:The list of reports reached its limit.`,
  producer: $localize`:@@onboarding.compare.producer:Producer`,
  parser: $localize`:@@onboarding.compare.parser:Parser`,
  noParser: $localize`:@@onboarding.compare.no-parser:No parser read it`,
  received: $localize`:@@onboarding.compare.received:Received`,
  reprocessed: $localize`:@@onboarding.compare.reprocessed:This report was read again after it first arrived.`,

  comparisonTitle: $localize`:@@onboarding.compare.comparison-title:Report compared with Evidgate`,
  loadingComparison: $localize`:@@onboarding.compare.loading-comparison:Loading the comparison`,
  matchTitle: $localize`:@@onboarding.compare.match-title:Matches the report`,
  match: $localize`:@@onboarding.compare.match:Every count the report states equals what Evidgate counted, and no difference was recorded. This compares counts only, not how the tests went.`,
  notMatchTitle: $localize`:@@onboarding.compare.not-match-title:Not a confirmed match`,
  countsDiffer: $localize`:@@onboarding.compare.counts-differ:At least one count in the report differs from what Evidgate counted.`,
  countsMissing: $localize`:@@onboarding.compare.counts-missing:The report does not state every count, so the counts cannot be confirmed.`,
  differencesRecorded: $localize`:@@onboarding.compare.differences-recorded:Evidgate recorded differences for this report.`,
  partialTitle: $localize`:@@onboarding.compare.partial-title:Report read in part`,
  partial: $localize`:@@onboarding.compare.partial:Evidgate read this report but recorded differences, listed below.`,
  malformedTitle: $localize`:@@onboarding.compare.malformed-title:The report could not be read`,
  unsupportedTitle: $localize`:@@onboarding.compare.unsupported-title:This report is not supported`,
  refused: $localize`:@@onboarding.compare.refused:Nothing was read from this report, so there are no counts to compare.`,
  reason: $localize`:@@onboarding.compare.reason:Reason`,

  countsCaption: $localize`:@@onboarding.compare.counts-caption:Counts stated by the producer and counted by Evidgate`,
  countColumn: $localize`:@@onboarding.compare.count-column:Count`,
  declaredColumn: $localize`:@@onboarding.compare.declared-column:Stated by the producer`,
  observedColumn: $localize`:@@onboarding.compare.observed-column:Counted by Evidgate`,
  agreementColumn: $localize`:@@onboarding.compare.agreement-column:Agreement`,
  notStated: $localize`:@@onboarding.compare.not-stated:not stated by the producer`,
  same: $localize`:@@onboarding.compare.same:Same`,
  different: $localize`:@@onboarding.compare.different:Different`,
  unconfirmed: $localize`:@@onboarding.compare.unconfirmed:Cannot be confirmed`,

  differencesTitle: $localize`:@@onboarding.compare.differences-title:Differences recorded`,
  noDifferences: $localize`:@@onboarding.compare.no-differences:No difference was recorded for this report.`,
  attribution: $localize`:@@onboarding.compare.attribution:Evidgate does not store which test case caused these differences.`,
  unknownCode: $localize`:@@onboarding.compare.unknown-code:This version of the app does not know this code.`,
  mapCases: $localize`:@@onboarding.compare.map-cases:Map unmapped cases`,

  casesTitle: $localize`:@@onboarding.compare.cases-title:Test cases Evidgate counted`,
  casesCaption: $localize`:@@onboarding.compare.cases-caption:Test cases counted from this report`,
  caseColumn: $localize`:@@onboarding.compare.case-column:Test case`,
  statusColumn: $localize`:@@onboarding.compare.status-column:Status in the report`,
  eventsColumn: $localize`:@@onboarding.compare.events-column:Times reported`,
  noteColumn: $localize`:@@onboarding.compare.note-column:Note`,
  repeated: $localize`:@@onboarding.compare.repeated:Reported more than once`,
  noNote: $localize`:@@onboarding.compare.no-note:None`,
  noStatus: $localize`:@@onboarding.compare.no-status:not stated by the producer`,
  noCases: $localize`:@@onboarding.compare.no-cases:Evidgate counted no test case from this report.`,
  moreCases: $localize`:@@onboarding.compare.more-cases:Load more test cases`,
  loadingMoreCases: $localize`:@@onboarding.compare.loading-more-cases:Loading more test cases`,
  casesCapped: $localize`:@@onboarding.compare.cases-capped:The list of test cases reached its limit.`,
} as const;

export const COUNT_LABELS: Readonly<Record<CountKind, string>> = {
  tests: $localize`:@@onboarding.compare.count-tests:Tests`,
  failures: $localize`:@@onboarding.compare.count-failures:Failures`,
  errors: $localize`:@@onboarding.compare.count-errors:Errors`,
  skipped: $localize`:@@onboarding.compare.count-skipped:Skipped`,
};

const DISCREPANCY_TEXT: Readonly<Record<string, string>> = {
  count_mismatch: $localize`:@@onboarding.compare.code-count-mismatch:The number of tests the report states differs from the number of test cases it contains.`,
  status_mismatch: $localize`:@@onboarding.compare.code-status-mismatch:The failures, errors or skipped numbers the report states differ from what its test cases show.`,
  unmapped_case: $localize`:@@onboarding.compare.code-unmapped-case:The report names a test case the run did not plan, so it added no result.`,
  duplicate_case: $localize`:@@onboarding.compare.code-duplicate-case:Two test cases in the report stand for the same planned execution. They count once, with the more severe status.`,
  identity_dropped: $localize`:@@onboarding.compare.code-identity-dropped:The identity of a test case the run did not plan could not be kept, so it cannot be mapped later.`,
  malformed: $localize`:@@onboarding.compare.code-malformed:The file was refused before any test case was read.`,
};

const REASON_TEXT: Readonly<Record<string, string>> = {
  unknown_producer_kind: $localize`:@@onboarding.compare.reason-unknown-producer-kind:Evidgate has no parser for this kind of producer.`,
  producer_unknown: $localize`:@@onboarding.compare.reason-producer-unknown:The run did not say which tool produced this report.`,
  producer_invalid: $localize`:@@onboarding.compare.reason-producer-invalid:The producer named for this report is not in a form Evidgate can store.`,
  producer_ambiguous: $localize`:@@onboarding.compare.reason-producer-ambiguous:The parts of the run named more than one producer.`,
  dtd_prohibited: $localize`:@@onboarding.compare.reason-dtd-prohibited:The file declares a document type (DTD), which is not allowed.`,
  depth_exceeded: $localize`:@@onboarding.compare.reason-depth-exceeded:The file is nested too deeply.`,
  size_exceeded: $localize`:@@onboarding.compare.reason-size-exceeded:The content is larger than allowed.`,
  timeout: $localize`:@@onboarding.compare.reason-timeout:Reading the file took too long.`,
  malformed: $localize`:@@onboarding.compare.reason-malformed:The file is not well formed, or is not the kind of report expected.`,
  unsafe_entry_name: $localize`:@@onboarding.compare.reason-unsafe-entry-name:The archive holds an entry with an unsafe name.`,
  duplicate_entry: $localize`:@@onboarding.compare.reason-duplicate-entry:The archive holds two entries with the same path.`,
  entry_count_exceeded: $localize`:@@onboarding.compare.reason-entry-count:The archive holds too many entries.`,
  compression_ratio_exceeded: $localize`:@@onboarding.compare.reason-compression-ratio:An entry of the archive expands far more than allowed.`,
  nesting_exceeded: $localize`:@@onboarding.compare.reason-nesting:The archives are nested too deeply.`,
  parse_oom: $localize`:@@onboarding.compare.reason-parse-oom:Reading the file needed more memory than allowed.`,
  parse_timeout: $localize`:@@onboarding.compare.reason-parse-timeout:Reading the file took too long, so it was stopped.`,
  parse_crashed: $localize`:@@onboarding.compare.reason-parse-crashed:The reader stopped unexpectedly on this file.`,
  too_large: $localize`:@@onboarding.compare.reason-too-large:The file is larger than allowed for this kind of artifact.`,
  cap_exceeded: $localize`:@@onboarding.compare.reason-cap-exceeded:The report holds more test cases than allowed.`,
  size_mismatch: $localize`:@@onboarding.compare.reason-size-mismatch:The stored file does not have the size that was declared.`,
  checksum_mismatch: $localize`:@@onboarding.compare.reason-checksum-mismatch:The stored file does not have the checksum that was declared.`,
  media_type_mismatch: $localize`:@@onboarding.compare.reason-media-type:The file's type is not the one that was declared.`,
  object_missing: $localize`:@@onboarding.compare.reason-object-missing:The stored file could not be found.`,
  upload_expired: $localize`:@@onboarding.compare.reason-upload-expired:The upload expired before it was completed.`,
  secret_rejected: $localize`:@@onboarding.compare.reason-secret-rejected:A secret was found in the file and the project's policy rejects such files.`,
};

/** `null` for a code or reason a later server added; the caller shows the raw word then. */
export function discrepancyText(code: string): string | null {
  return Object.hasOwn(DISCREPANCY_TEXT, code) ? (DISCREPANCY_TEXT[code] ?? null) : null;
}

export function reasonText(reason: string): string | null {
  return Object.hasOwn(REASON_TEXT, reason) ? (REASON_TEXT[reason] ?? null) : null;
}

const OUTCOME_LABELS: Readonly<Record<RunReport['outcome'], string>> = {
  mapped: $localize`:@@onboarding.compare.outcome-mapped:Read`,
  partial: $localize`:@@onboarding.compare.outcome-partial:Read in part`,
  malformed: $localize`:@@onboarding.compare.outcome-malformed:Could not be read`,
  unsupported: $localize`:@@onboarding.compare.outcome-unsupported:Not supported`,
};

/** One line naming a report in the selector; the producer's word is shown, never interpreted. */
export function reportLabel(report: RunReport, receivedAt: string): string {
  const producer = escapeFormatChars(report.producer_kind);
  return `${receivedAt} · ${producer} · ${OUTCOME_LABELS[report.outcome]}`;
}

export function olderLoadedLabel(total: number): string {
  return $localize`:@@onboarding.compare.older-loaded:Older reports loaded. Reports in the list: ${total}:total:`;
}

export function casesShownLabel(total: number): string {
  return $localize`:@@onboarding.compare.cases-shown:Test cases shown: ${total}:total:`;
}

export function countLabel(count: number): string {
  return $localize`:@@onboarding.compare.count:Count: ${count}:count:`;
}

export interface Verdict {
  readonly tone: 'info' | 'warning' | 'destructive';
  readonly title: string;
  readonly text: string;
}

export function verdictOf(report: ReportComparison): Verdict {
  const status = report.summary.status;
  if (status === 'malformed') {
    return { tone: 'destructive', title: COMPARE_COPY.malformedTitle, text: COMPARE_COPY.refused };
  }
  if (status === 'unsupported') {
    return { tone: 'warning', title: COMPARE_COPY.unsupportedTitle, text: COMPARE_COPY.refused };
  }
  if (matchesReport(report)) {
    // Neutral: the counts agree, which says nothing about whether the tests passed.
    return { tone: 'info', title: COMPARE_COPY.matchTitle, text: COMPARE_COPY.match };
  }
  const rows = countRows(report);
  const recorded = report.discrepancies.length > 0 || report.discrepancy_counts.length > 0;
  const why = [
    status === 'partial' ? COMPARE_COPY.partial : null,
    rows.some((row) => row.declared !== null && row.declared !== row.observed)
      ? COMPARE_COPY.countsDiffer
      : null,
    rows.some((row) => row.declared === null) ? COMPARE_COPY.countsMissing : null,
    status !== 'partial' && recorded ? COMPARE_COPY.differencesRecorded : null,
  ];
  return {
    tone: 'warning',
    title: status === 'partial' ? COMPARE_COPY.partialTitle : COMPARE_COPY.notMatchTitle,
    text: why.filter((sentence) => sentence !== null).join(' '),
  };
}
