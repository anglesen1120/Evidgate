import type { CreateTestReportRequest } from '@evidgate/sdk';

/** The scopes picked from a list; a release is named by its id instead. */
export type PickerScope = 'feature_nodes' | 'requirements';
export type BuilderScope = PickerScope | 'release';
export type BuilderLanguage = CreateTestReportRequest['language'];
export type ReportSection = CreateTestReportRequest['sections'][number];

export const REPORT_SECTIONS: readonly ReportSection[] = [
  'test_plan',
  'test_cases',
  'traceability',
  'execution',
  'automated_results',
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

/** Automated results exist only for a release; the server refuses the section elsewhere. */
export function sectionsFor(
  scopeKind: CreateTestReportRequest['scope_kind'],
): readonly ReportSection[] {
  return scopeKind === 'release'
    ? REPORT_SECTIONS
    : REPORT_SECTIONS.filter((section) => section !== 'automated_results');
}

/** The draft under another scope: the release-only section starts ticked there and leaves with it. */
export function withScope(draft: ReportDraft, scopeKind: BuilderScope): ReportDraft {
  if (scopeKind === draft.scopeKind) return draft;
  const sections: ReportSection[] = draft.sections.filter(
    (section) => section !== 'automated_results',
  );
  if (scopeKind === 'release') sections.push('automated_results');
  return { ...draft, scopeKind, sections };
}

export function defaultDraft(locale: string): ReportDraft {
  return {
    scopeKind: 'feature_nodes',
    sections: sectionsFor('feature_nodes'),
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
    sections: sectionsFor(scopeKind).filter((section) => draft.sections.includes(section)),
    language: draft.language,
    strategy: optionalText(draft.strategy),
    environment: optionalText(draft.environment),
  };
}
