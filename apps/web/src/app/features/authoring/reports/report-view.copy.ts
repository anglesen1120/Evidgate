import type { ReportFormat, TestReportDetailDto } from '@evidgate/sdk';

export const REPORT_VIEW_COPY = {
  title: $localize`:@@authoring.reports.view.title:Test report`,
  created: $localize`:@@authoring.reports.view.created:Created`,
  scope: $localize`:@@authoring.reports.view.scope:Scope`,
  language: $localize`:@@authoring.reports.view.language:Report language`,
  hash: $localize`:@@authoring.reports.view.content-hash:Content hash`,
  back: $localize`:@@authoring.reports.view.back:Back to reports`,
  sections: $localize`:@@authoring.reports.view.sections:Report sections`,
  loading: $localize`:@@authoring.reports.view.loading:Loading report…`,
  unreadable: $localize`:@@authoring.reports.view.unreadable:This report cannot be displayed`,
  unreadableHint: $localize`:@@authoring.reports.view.unreadable-hint:You can still download it.`,
  expandAll: $localize`:@@authoring.reports.view.expand-all:Expand all on this page`,
  collapseAll: $localize`:@@authoring.reports.view.collapse-all:Collapse all on this page`,
  page: (page: number, caption: string): string =>
    $localize`:@@authoring.reports.view.page:Page ${page}:page:, ${caption}:caption:`,
} as const;

export const REPORT_SCOPE_KINDS: Readonly<
  Partial<Record<TestReportDetailDto['scope_kind'], string>>
> = {
  feature_nodes: $localize`:@@authoring.reports.view.scope-feature-nodes:Feature nodes`,
  requirements: $localize`:@@authoring.reports.view.scope-requirements:Requirements`,
};

export const REPORT_LANGUAGES: Readonly<Record<'en' | 'vi', string>> = {
  en: $localize`:@@authoring.reports.view.language-en:English`,
  vi: $localize`:@@authoring.reports.view.language-vi:Vietnamese`,
};

export const REPORT_FORMATS: readonly ReportFormat[] = ['xlsx', 'docx', 'pdf'];

export const REPORT_FORMAT_NAMES: Readonly<Record<ReportFormat, string>> = {
  xlsx: 'XLSX',
  docx: 'DOCX',
  pdf: 'PDF',
};

export const REPORT_DOWNLOAD_COPY = {
  download: (format: ReportFormat): string =>
    $localize`:@@authoring.reports.download.button:Download ${REPORT_FORMAT_NAMES[format]}:format:`,
  preparing: (format: ReportFormat): string =>
    $localize`:@@authoring.reports.download.preparing:Preparing ${REPORT_FORMAT_NAMES[format]}:format:…`,
  started: $localize`:@@authoring.reports.download.started:Download started`,
  tooLarge: $localize`:@@authoring.reports.download.format-too-large:Too large for this format. Create a report with a smaller scope.`,
  unrenderable: $localize`:@@authoring.reports.download.unrenderable:This report cannot be turned into a file. Create a new report.`,
  pdfBusy: $localize`:@@authoring.reports.download.pdf-busy:Another PDF is being prepared.`,
  forbidden: $localize`:@@authoring.reports.download.forbidden:You no longer have access`,
  gone: $localize`:@@authoring.reports.download.gone:This report no longer exists`,
  failed: $localize`:@@authoring.reports.download.failed:Download failed`,
  retry: $localize`:@@authoring.reports.download.retry:Try again`,
  pdfLimit: (limit: string): string =>
    $localize`:@@authoring.reports.download.pdf-limit:This report is over the PDF ${limit}:limit:. Download it in another format.`,
} as const;

/** The server names the exceeded PDF limit in `details[].reason`. */
export const REPORT_PDF_LIMITS: Readonly<Record<string, string>> = {
  pdf_rows: $localize`:@@authoring.reports.download.limit-rows:row limit`,
  pdf_characters: $localize`:@@authoring.reports.download.limit-characters:character limit`,
  pdf_lines: $localize`:@@authoring.reports.download.limit-lines:line limit`,
  pdf_pages: $localize`:@@authoring.reports.download.limit-pages:page limit`,
};

export const REPORT_PDF_LIMIT_UNKNOWN = $localize`:@@authoring.reports.download.limit-unknown:size limit`;
