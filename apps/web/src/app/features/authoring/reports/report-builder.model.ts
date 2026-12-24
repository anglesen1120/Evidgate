import type { CreateTestReportRequest } from '@evidgate/sdk';

export type BuilderScope = 'feature_nodes' | 'requirements';
export type BuilderLanguage = CreateTestReportRequest['language'];
export type ReportSection = CreateTestReportRequest['sections'][number];

export const REPORT_SECTIONS: readonly ReportSection[] = [
  'test_plan',
  'test_cases',
  'traceability',
  'execution',
];
export const MAX_SELECTED = 1000;
export const MAX_TEXT = 2000;

export interface ReportDraft {
  readonly scopeKind: BuilderScope;
  readonly sections: readonly ReportSection[];
  readonly language: BuilderLanguage;
  readonly strategy: string;
  readonly environment: string;
}

export const BUILDER_FIELDS = [
  'scope_kind',
  'selected_ids',
  'sections',
  'language',
  'strategy',
  'environment',
] as const;
export type BuilderField = (typeof BUILDER_FIELDS)[number];

/** Control ids shared by the labels, the error summary links and the specs. */
export const BUILDER_IDS: Readonly<Record<BuilderField, string>> = {
  scope_kind: 'report-builder-scope',
  selected_ids: 'report-builder-selection',
  sections: 'report-builder-sections',
  language: 'report-builder-language',
  strategy: 'report-builder-strategy',
  environment: 'report-builder-environment',
};

export function defaultDraft(locale: string): ReportDraft {
  return {
    scopeKind: 'feature_nodes',
    sections: REPORT_SECTIONS,
    language: locale.toLowerCase().startsWith('vi') ? 'vi' : 'en',
    strategy: '',
    environment: '',
  };
}

/** The server limit counts Unicode code points, not the UTF-16 units `maxlength` counts. */
export function codePointLength(value: string): number {
  let length = 0;
  for (let index = 0; index < value.length; length += 1) {
    index += (value.codePointAt(index) ?? 0) > 0xffff ? 2 : 1;
  }
  return length;
}

const optionalText = (value: string): string | null => (value.trim() === '' ? null : value);

/** `scopeKind` differs from the draft only for the fixed manual-run scope. */
export function createBody(
  draft: ReportDraft,
  selectedIds: readonly string[],
  scopeKind: CreateTestReportRequest['scope_kind'] = draft.scopeKind,
): CreateTestReportRequest {
  return {
    scope_kind: scopeKind,
    selected_ids: [...selectedIds],
    sections: REPORT_SECTIONS.filter((section) => draft.sections.includes(section)),
    language: draft.language,
    strategy: optionalText(draft.strategy),
    environment: optionalText(draft.environment),
  };
}
