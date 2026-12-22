// Request validation and variant outcomes for the test-report fixture scenario.

import type { CreateTestReportRequest, ErrorEnvelopeDetail } from '@evidgate/sdk';
import {
  REPORT_FEATURE_NODE_IDS,
  REPORT_REQUIREMENT_IDS,
  REPORT_SECTION_IDS,
  type ReportLanguage,
  type ReportScopeKind,
  type ReportSectionId,
} from './fixture-report-payload';

export type ReportFailureOutcome = 'report_too_large' | 'build_failed';

export type CreateValidation =
  | { readonly ok: true; readonly request: CreateTestReportRequest }
  | { readonly ok: false; readonly details: readonly ErrorEnvelopeDetail[] };

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const KNOWN_MEMBERS = [
  'scope_kind',
  'selected_ids',
  'sections',
  'language',
  'strategy',
  'environment',
];

export function failureOutcomeOfVariant(variant: string): ReportFailureOutcome | null {
  const normalized = variant.replace(/_/g, '-');
  if (normalized.includes('report-too-large')) return 'report_too_large';
  if (normalized.includes('build-failed')) return 'build_failed';
  return null;
}

function scopeOf(value: unknown, details: ErrorEnvelopeDetail[]): ReportScopeKind | null {
  if (value === 'feature_nodes' || value === 'requirements') return value;
  if (value === 'manual_run' || value === 'release') {
    details.push({ path: '/scope_kind', reason: 'unsupported_scope' });
    return null;
  }
  details.push({ path: '/scope_kind', reason: 'invalid_value' });
  return null;
}

function languageOf(value: unknown, details: ErrorEnvelopeDetail[]): ReportLanguage | null {
  if (value === 'vi' || value === 'en') return value;
  details.push({ path: '/language', reason: 'invalid_value' });
  return null;
}

function selectionOf(
  value: unknown,
  scopeKind: ReportScopeKind | null,
  details: ErrorEnvelopeDetail[],
): string[] | null {
  if (!Array.isArray(value)) {
    details.push({ path: '/selected_ids', reason: 'invalid_type' });
    return null;
  }
  if (value.length < 1 || value.length > 1000) {
    details.push({ path: '/selected_ids', reason: 'out_of_range' });
    return null;
  }
  if (!value.every((id) => typeof id === 'string' && UUID.test(id))) {
    details.push({ path: '/selected_ids', reason: 'invalid_id' });
    return null;
  }
  const ids = value.filter((id): id is string => typeof id === 'string');
  if (new Set(ids).size !== ids.length) {
    details.push({ path: '/selected_ids', reason: 'duplicate' });
    return null;
  }
  if (scopeKind !== null) {
    const allowed =
      scopeKind === 'feature_nodes' ? REPORT_FEATURE_NODE_IDS : REPORT_REQUIREMENT_IDS;
    if (ids.some((id) => !allowed.includes(id))) {
      details.push({ path: '/selected_ids', reason: 'unknown_selection' });
      return null;
    }
  }
  return [...ids].sort();
}

function sectionsOf(value: unknown, details: ErrorEnvelopeDetail[]): ReportSectionId[] | null {
  if (!Array.isArray(value)) {
    details.push({ path: '/sections', reason: 'invalid_type' });
    return null;
  }
  if (value.length < 1 || value.length > 4) {
    details.push({ path: '/sections', reason: 'out_of_range' });
    return null;
  }
  const sections: ReportSectionId[] = [];
  for (let index = 0; index < value.length; index += 1) {
    const match = REPORT_SECTION_IDS.find((id) => id === value[index]);
    if (match === undefined) {
      details.push({ path: '/sections/' + index, reason: 'unsupported_section' });
    } else if (sections.includes(match)) {
      details.push({ path: '/sections/' + index, reason: 'duplicate' });
    } else {
      sections.push(match);
    }
  }
  return sections.length === value.length ? sections : null;
}

function freeText(value: unknown, field: string, details: ErrorEnvelopeDetail[]): string | null {
  if (value === undefined || value === null) return null;
  if (typeof value !== 'string') {
    details.push({ path: '/' + field, reason: 'invalid_type' });
    return null;
  }
  if (Array.from(value).length > 2000) {
    details.push({ path: '/' + field, reason: 'too_long' });
    return null;
  }
  return value;
}

export function validateCreateReport(body: Record<string, unknown>): CreateValidation {
  const details: ErrorEnvelopeDetail[] = [];
  for (const member of Object.keys(body)) {
    if (!KNOWN_MEMBERS.includes(member)) {
      details.push({ path: '/' + member, reason: 'unknown_member' });
    }
  }
  const scopeKind = scopeOf(body['scope_kind'], details);
  const language = languageOf(body['language'], details);
  const selectedIds = selectionOf(body['selected_ids'], scopeKind, details);
  const sections = sectionsOf(body['sections'], details);
  const strategy = freeText(body['strategy'], 'strategy', details);
  const environment = freeText(body['environment'], 'environment', details);
  if (
    details.length > 0 ||
    scopeKind === null ||
    language === null ||
    selectedIds === null ||
    sections === null
  ) {
    return { ok: false, details };
  }
  return {
    ok: true,
    request: {
      scope_kind: scopeKind,
      selected_ids: selectedIds,
      sections,
      language,
      strategy,
      environment,
    },
  };
}
