// The members a release report adds to a snapshot: the release as scope, the plain-words scope note,
// the recorded release decision and the automated results of each component.

import { RELEASE_BINDINGS } from './fixture-catalog-release-rows';
import { MANUAL_RELEASE_DRAFT, MANUAL_RELEASE_UNREADABLE } from './fixture-manual-run-seed';
import type { ReportLanguage } from './fixture-report-payload';
import { requirementId } from './fixture-requirement-seed';

/** The releases a report can name; the unreadable one exists, only the field's read is refused. */
export const REPORT_RELEASE_IDS: readonly string[] = [
  ...RELEASE_BINDINGS.map((binding) => binding.release_id),
  MANUAL_RELEASE_UNREADABLE,
];
export const REPORT_DRAFT_RELEASE_ID = MANUAL_RELEASE_DRAFT;

export function releaseTitle(releaseId: string): string | null {
  return RELEASE_BINDINGS.find((b) => b.release_id === releaseId)?.release_name ?? null;
}

const WORDS = {
  en: {
    scopeNote:
      'Only requirements that have a test case in this release are listed. Requirements without one are not listed, so this is not full requirement coverage.',
    releaseDecision: 'Release decision',
    reasons: 'Reasons',
    componentFailed: 'A component failed',
    decisionId: 'Decision ID',
    title: 'Automated results',
    component: 'Component',
    label: 'Label',
    digest: 'Digest',
    run: 'Run',
    revision: 'Evidence revision',
    decision: 'Decision',
    case: 'Case',
    outcome: 'Outcome',
    requirement: 'Requirement',
    totalCases: 'Total cases',
    notLinked: 'Not linked to a current requirement',
    noRunDecision: 'no run decision was used',
    outcomes: {
      passed: 'Passed',
      failed: 'Failed',
      timed_out: 'Timed out',
      error: 'Error',
      blocked: 'Blocked',
      skipped: 'Skipped',
      flaky: 'Flaky',
      unknown: 'Unknown',
      no_result: 'No result',
    },
    componentRunUnbound: 'No counted run is bound to a component',
  },
  vi: {
    scopeNote:
      'Chỉ liệt kê các yêu cầu có ca kiểm thử trong bản phát hành này. Yêu cầu không có ca kiểm thử không được liệt kê, nên đây không phải là độ phủ yêu cầu đầy đủ.',
    releaseDecision: 'Quyết định phát hành',
    reasons: 'Lý do',
    componentFailed: 'Thành phần không đạt',
    decisionId: 'Mã quyết định',
    title: 'Kết quả tự động',
    component: 'Thành phần',
    label: 'Nhãn',
    digest: 'Digest',
    run: 'Lượt chạy',
    revision: 'Phiên bản bằng chứng',
    decision: 'Quyết định',
    case: 'Ca kiểm thử',
    outcome: 'Kết quả',
    requirement: 'Yêu cầu',
    totalCases: 'Tổng số ca kiểm thử',
    notLinked: 'Chưa liên kết với yêu cầu hiện hành nào',
    noRunDecision: 'không dùng quyết định của lượt chạy nào',
    outcomes: {
      passed: 'Đạt',
      failed: 'Không đạt',
      timed_out: 'Quá thời gian',
      error: 'Lỗi',
      blocked: 'Bị chặn',
      skipped: 'Bỏ qua',
      flaky: 'Chập chờn',
      unknown: 'Không rõ',
      no_result: 'Chưa có kết quả',
    },
    componentRunUnbound: 'Không có lượt chạy được tính nào gắn với thành phần',
  },
} as const;

export function releaseScopeNote(language: ReportLanguage): string {
  return WORDS[language].scopeNote;
}

export function releaseDecision(language: ReportLanguage): Record<string, unknown> {
  const words = WORDS[language];
  return {
    label: words.releaseDecision,
    state: 'recorded',
    decision: 'FAIL',
    reasons_label: words.reasons,
    reasons: [`${words.componentFailed} (component_failed)`],
    decision_id_label: words.decisionId,
    decision_id: '018f0000-0000-7000-8000-0000000000e1',
  };
}

/** The order every component lists its counts in, zeros included. */
const OUTCOMES = [
  'passed',
  'failed',
  'timed_out',
  'error',
  'blocked',
  'skipped',
  'flaky',
  'unknown',
  'no_result',
] as const;

/** `sha256:` and 12 hex characters. */
const SHORT_DIGEST_LENGTH = 19;

interface OutcomeCase {
  readonly id: string;
  readonly name: string;
  readonly outcome: (typeof OUTCOMES)[number];
}

const CARD: OutcomeCase = { id: 'case-pay', name: 'Checkout pays with a card', outcome: 'passed' };
const REFUND: OutcomeCase = {
  id: 'case-refund',
  name: 'Refund appears in order history after an administrator refunds a partly shipped order',
  outcome: 'flaky',
};
const EXPIRED: OutcomeCase = { id: 'case-expired', name: 'Expired card', outcome: 'failed' };
const SEARCH: OutcomeCase = { id: 'case-search', name: 'Tìm kiếm có dấu', outcome: 'no_result' };

export function automatedResults(language: ReportLanguage): Record<string, unknown> {
  const words = WORDS[language];
  const cases = (...rows: readonly OutcomeCase[]): Record<string, unknown>[] =>
    rows.map((row) => ({ ...row, outcome_label: words.outcomes[row.outcome] }));
  const counts = (...rows: readonly OutcomeCase[]): Record<string, unknown>[] =>
    OUTCOMES.map((key) => ({
      key,
      label: words.outcomes[key],
      count: rows.filter((row) => row.outcome === key).length,
    }));
  return {
    title: words.title,
    scope_note: words.scopeNote,
    labels: {
      component: words.component,
      label: words.label,
      digest: words.digest,
      run: words.run,
      revision: words.revision,
      decision: words.decision,
      reasons: words.reasons,
      case: words.case,
      outcome: words.outcome,
      requirement: words.requirement,
      total_cases: words.totalCases,
      not_linked: words.notLinked,
    },
    components: [
      {
        key: 'web',
        label: 'Storefront web checkout and account pages',
        digest: `sha256:${'a'.repeat(64)}`.slice(0, SHORT_DIGEST_LENGTH),
        run: {
          state: 'counted',
          run_id: '018f0000-0000-7000-8000-0000000000e2',
          evidence_revision: 3,
          decision: 'FAIL',
          reasons: ['required_test_failed'],
        },
        total_cases: 4,
        counts: counts(CARD, REFUND, EXPIRED, SEARCH),
        groups: [
          {
            requirement: {
              id: requirementId(2),
              ref: 'JIRA-142',
              title: 'As a shopper I can pay by card',
              version_no: 2,
            },
            count: 3,
            cases: cases(CARD, EXPIRED, REFUND),
          },
          { requirement: null, label: words.notLinked, count: 1, cases: cases(SEARCH) },
        ],
      },
      {
        key: 'api',
        label: null,
        digest: null,
        run: {
          state: 'none',
          note: words.noRunDecision,
          reasons: [`${words.componentRunUnbound} (component_run_unbound)`],
        },
        total_cases: 0,
        counts: counts(),
        groups: [],
      },
    ],
  };
}
