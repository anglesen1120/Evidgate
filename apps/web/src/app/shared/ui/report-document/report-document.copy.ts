import type { TestReportDetailDto } from '@evidgate/sdk';
import type { ReportLanguage } from './report-document';

/** Text of the document renderer and the report facts, shared by every screen that shows a report. */
export const REPORT_DOCUMENT_COPY = {
  sections: $localize`:@@shared.report-document.sections:Report sections`,
  expandAll: $localize`:@@shared.report-document.expand-all:Expand all on this page`,
  collapseAll: $localize`:@@shared.report-document.collapse-all:Collapse all on this page`,
  page: (page: number, caption: string): string =>
    $localize`:@@shared.report-document.page:Page ${page}:page:, ${caption}:caption:`,
} as const;

export const REPORT_SCOPE_KINDS: Readonly<
  Partial<Record<TestReportDetailDto['scope_kind'], string>>
> = {
  feature_nodes: $localize`:@@shared.report-document.scope-feature-nodes:Feature nodes`,
  requirements: $localize`:@@shared.report-document.scope-requirements:Requirements`,
  manual_run: $localize`:@@shared.report-document.scope-manual-run:Manual run`,
  release: $localize`:@@shared.report-document.scope-release:Release`,
};

export const REPORT_LANGUAGES: Readonly<Record<ReportLanguage, string>> = {
  en: $localize`:@@shared.report-document.language-en:English`,
  vi: $localize`:@@shared.report-document.language-vi:Vietnamese`,
};
