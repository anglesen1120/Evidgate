// Request validation of the manual-run fixture scenario: every check answers the first refusal
// the server would, before any idempotent write stores a row.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import { AUTHORING_CASES } from './fixture-authoring-cases';
import type { FixtureEntry } from './fixture-catalog';
import type { GeneratedCaseRegistry } from './fixture-generated-cases';
import { refuse } from './fixture-manual-run-answers';
import {
  MANUAL_ENV_REVISION,
  MANUAL_RELEASE_ACTIVE,
  MANUAL_RELEASE_DRAFT,
  MANUAL_RELEASE_UNKNOWN,
  MANUAL_RELEASE_UNREADABLE,
  POOL_CASE_IDS,
} from './fixture-manual-run-seed';

const CASE_MAX = 500;
const RELEASE_ACTIVE_SECOND = '018f0000-0000-7000-8000-000000000092';

export interface SelectionOutcome {
  readonly taken: string[];
  readonly retired: number;
  readonly notApproved: number;
}

export interface CreateFields {
  readonly name: string;
  readonly buildLabel: string;
  readonly releaseId: string | null;
  readonly environmentId: string | null;
  readonly selection: SelectionOutcome;
}

export function isUuid(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
  );
}

export function invalidField(
  request: HttpRequest<unknown>,
  operation: string,
  path: string,
  reason: string,
): FixtureEntry {
  return refuse(request, operation, 422, 'request_invalid', [{ path, reason }]);
}

/** The slow and loading variants answer late; every other variant answers at once. */
export function withVariantLatency(entry: FixtureEntry, variant: string): FixtureEntry {
  if (variant !== 'slow' && variant !== 'loading') return entry;
  const latency = variant === 'slow' ? 1200 : 60_000;
  return { ...entry, document: { ...entry.document, latency_ms: latency } };
}

function caseStateOf(id: string): 'approved' | 'draft' | 'retired' | 'unknown' {
  const known = AUTHORING_CASES.find((row) => row.case_id === id);
  if (known !== undefined) return known.state;
  const bulk = /^018f0000-0000-7000-8000-(\d{12})$/.exec(id);
  if (bulk?.[1]) {
    const index = Number(bulk[1]) - 1000;
    if (index >= 0 && index < 205)
      return AUTHORING_CASES[index % AUTHORING_CASES.length]?.state ?? 'unknown';
  }
  return 'unknown';
}

function selectCases(
  request: HttpRequest<unknown>,
  operation: string,
  cases: readonly unknown[],
  generated: GeneratedCaseRegistry,
): SelectionOutcome | FixtureEntry {
  if (cases.length > CASE_MAX)
    return invalidField(request, operation, '/selection', 'too_many_cases');
  if (cases.length < 1 || !cases.every(isUuid)) {
    return invalidField(request, operation, '/selection/case_ids', 'out_of_range');
  }
  const taken: string[] = [];
  let retired = 0;
  let notApproved = 0;
  for (const id of cases) {
    const state = generated.get(id)?.detail.state ?? caseStateOf(id);
    if (state === 'unknown') return refuse(request, operation, 404, 'not_found');
    if (state === 'approved') taken.push(id);
    else if (state === 'retired') retired += 1;
    else notApproved += 1;
  }
  if (taken.length === 0) return invalidField(request, operation, '/selection', 'no_approved_case');
  return { taken, retired, notApproved };
}

function selectRequirements(
  request: HttpRequest<unknown>,
  operation: string,
  requirements: readonly unknown[],
  generated: GeneratedCaseRegistry,
): SelectionOutcome | FixtureEntry {
  if (requirements.length < 1 || requirements.length > 50 || !requirements.every(isUuid)) {
    return invalidField(request, operation, '/selection/requirement_ids', 'out_of_range');
  }
  const made = generated.forRequirements(requirements).map((row) => row.detail.case_id);
  if (made.length > 0) return { taken: made, retired: 0, notApproved: 0 };
  const taken = [...POOL_CASE_IDS.slice(0, Math.min(50, requirements.length * 2))];
  return { taken, retired: 1, notApproved: 1 };
}

function resolveSelection(
  request: HttpRequest<unknown>,
  operation: string,
  body: Readonly<Record<string, unknown>>,
  generated: GeneratedCaseRegistry,
): SelectionOutcome | FixtureEntry {
  const selection = body['selection'];
  if (selection === null || typeof selection !== 'object' || Array.isArray(selection)) {
    return invalidField(request, operation, '/selection', 'required');
  }
  const record = selection as Readonly<Record<string, unknown>>;
  const node = record['feature_node_id'];
  const requirements = record['requirement_ids'];
  const cases = record['case_ids'];
  const hasNode = node !== undefined && node !== null;
  const chosen = [hasNode, Array.isArray(requirements), Array.isArray(cases)].filter(
    Boolean,
  ).length;
  if (chosen !== 1) return invalidField(request, operation, '/selection', 'invalid');
  if (hasNode) {
    return isUuid(node)
      ? { taken: POOL_CASE_IDS.slice(0, 4), retired: 1, notApproved: 1 }
      : invalidField(request, operation, '/selection/feature_node_id', 'invalid');
  }
  if (Array.isArray(requirements)) {
    return selectRequirements(request, operation, requirements, generated);
  }
  if (Array.isArray(cases)) return selectCases(request, operation, cases, generated);
  return invalidField(request, operation, '/selection', 'invalid');
}

/** The 422 the server answers for a draft release on create, bind and close: its own code, no detail. */
export function releaseNotActive(request: HttpRequest<unknown>, operation: string): FixtureEntry {
  return refuse(request, operation, 422, 'release_not_active');
}

export function releaseRefusal(
  request: HttpRequest<unknown>,
  operation: string,
  releaseId: string,
): FixtureEntry | undefined {
  if (releaseId === MANUAL_RELEASE_DRAFT) return releaseNotActive(request, operation);
  if (releaseId === MANUAL_RELEASE_UNKNOWN) return refuse(request, operation, 404, 'not_found');
  if (releaseId === MANUAL_RELEASE_UNREADABLE) return refuse(request, operation, 403, 'forbidden');
  if (releaseId !== MANUAL_RELEASE_ACTIVE && releaseId !== RELEASE_ACTIVE_SECOND) {
    return refuse(request, operation, 404, 'not_found');
  }
  return undefined;
}

function boundedText(value: unknown, max: number): value is string {
  return typeof value === 'string' && value.trim() !== '' && Array.from(value).length <= max;
}

/** The create body, or the first refusal; the refusal for a draft release is a 422 like the server's. */
export function readCreateFields(
  request: HttpRequest<unknown>,
  operation: string,
  body: Readonly<Record<string, unknown>>,
  generated: GeneratedCaseRegistry,
): CreateFields | FixtureEntry {
  const name = body['name'];
  const buildLabel = body['build_label'];
  if (!boundedText(name, 200)) return invalidField(request, operation, '/name', 'invalid');
  if (!boundedText(buildLabel, 128)) {
    return invalidField(request, operation, '/build_label', 'invalid');
  }
  const releaseId = body['release_id'];
  if (releaseId !== undefined && releaseId !== null) {
    if (!isUuid(releaseId)) return invalidField(request, operation, '/release_id', 'invalid');
    const refused = releaseRefusal(request, operation, releaseId);
    if (refused !== undefined) return refused;
  }
  const environmentId = body['environment_revision_id'];
  if (environmentId !== undefined && environmentId !== null) {
    if (!isUuid(environmentId)) {
      return invalidField(request, operation, '/environment_revision_id', 'invalid');
    }
    if (environmentId !== MANUAL_ENV_REVISION) return refuse(request, operation, 404, 'not_found');
  }
  const selection = resolveSelection(request, operation, body, generated);
  if ('document' in selection) return selection;
  return {
    name,
    buildLabel,
    releaseId: typeof releaseId === 'string' ? releaseId : null,
    environmentId: typeof environmentId === 'string' ? environmentId : null,
    selection,
  };
}
