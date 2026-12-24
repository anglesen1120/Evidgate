import type { TestReportSummaryDto } from '@evidgate/sdk';

export const REPORT_HISTORY_COPY = {
  title: $localize`:@@authoring.reports.history.title:Test reports`,
  description: $localize`:@@authoring.reports.history.description:Reports appear here once built.`,
  refresh: $localize`:@@authoring.reports.history.refresh:Refresh`,
  newReport: $localize`:@@authoring.reports.history.new:New report`,
  readOnly: $localize`:@@authoring.reports.history.read-only:Read only: authoring write access is required.`,
  empty: $localize`:@@authoring.reports.history.empty:No test reports yet`,
  loading: $localize`:@@authoring.reports.history.loading:Loading test reports…`,
  caption: $localize`:@@authoring.reports.history.caption:Published reports`,
  created: $localize`:@@authoring.reports.history.created:Created`,
  scope: $localize`:@@authoring.reports.history.scope:Scope`,
  language: $localize`:@@authoring.reports.history.language:Language`,
  contentHash: $localize`:@@authoring.reports.history.content-hash:Content hash`,
  actions: $localize`:@@authoring.reports.history.actions:Actions`,
  pageFailed: $localize`:@@authoring.reports.history.page-failed:Could not load the report page`,
  retry: $localize`:@@authoring.reports.history.retry:Retry`,
  stalled: $localize`:@@authoring.reports.history.stalled:The report list did not advance. Try again.`,
  unresolved: $localize`:@@authoring.reports.history.unresolved:The request did not complete. Try again.`,
};

const SCOPE_LABELS: Partial<Record<TestReportSummaryDto['scope_kind'], string>> = {
  feature_nodes: $localize`:@@authoring.reports.history.scope-feature-nodes:Feature nodes`,
  requirements: $localize`:@@authoring.reports.history.scope-requirements:Requirements`,
  manual_run: $localize`:@@authoring.reports.history.scope-manual-run:Manual run`,
  release: $localize`:@@authoring.reports.history.scope-release:Release`,
};

const LANGUAGE_LABELS: Record<TestReportSummaryDto['language'], string> = {
  vi: $localize`:@@authoring.reports.history.language-vi:Vietnamese`,
  en: $localize`:@@authoring.reports.history.language-en:English`,
};

/** A scope kind with no screen of its own is shown as the server names it. */
export function reportScopeLabel(scope: TestReportSummaryDto['scope_kind']): string {
  return SCOPE_LABELS[scope] ?? scope;
}

export function reportLanguageLabel(language: TestReportSummaryDto['language']): string {
  return LANGUAGE_LABELS[language] ?? language;
}

/** Names one row's view action, so two rows are never announced alike. */
export function viewReportName(createdUtc: string): string {
  return $localize`:@@authoring.reports.history.view-name:View report created ${createdUtc}:created: UTC`;
}
