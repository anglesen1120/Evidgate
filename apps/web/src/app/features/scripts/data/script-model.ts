// The generated-scripts screen's wire types are the SDK's own: nothing here declares a second
// shape. This file only names the filters the list sends and the URL/history form they take.
import type { ParamMap } from '@angular/router';
import type {
  GeneratedScriptContentDto,
  GeneratedScriptDetailDto,
  GeneratedScriptListItemDto,
  GeneratedScriptListResponse,
  ProjectTestabilityDto,
  ScriptRetireReason,
  ScriptStabilitySummaryDto,
} from '@evidgate/sdk';

export type { ProjectTestabilityDto, ScriptRetireReason, ScriptStabilitySummaryDto };
export type ScriptListItem = GeneratedScriptListItemDto;
export type ScriptListResponse = GeneratedScriptListResponse;
export type ScriptDetail = GeneratedScriptDetailDto;
export type ScriptContent = GeneratedScriptContentDto;

export type ScriptStateFilter = ScriptListItem['state'];
export type ScriptRevisionFilter = ScriptListItem['revision_state'];

export interface ScriptListFilters {
  readonly state: ScriptStateFilter | null;
  readonly caseId: string | null;
  readonly revisionState: ScriptRevisionFilter | null;
}

/** URL query param names of the list screen. */
export const SCRIPT_QUERY = {
  state: 'state',
  caseId: 'case',
  revision: 'revision',
  script: 'script',
} as const;

export const SCRIPT_LIST_PAGE_SIZES = [20, 50, 100] as const;

/** Default page size: the first entry, also sent on every request so the server default never applies. */
export const SCRIPT_LIST_PAGE_SIZE = SCRIPT_LIST_PAGE_SIZES[0];

export interface ScriptListPlace {
  readonly projectId: string;
  readonly page: number;
  readonly pageSize: number;
  readonly cursors: readonly (string | null)[];
}

const STATES: readonly string[] = ['draft', 'active', 'flaky', 'retired'];
const REVISIONS: readonly string[] = ['none', 'approved'];

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export const NO_FILTERS: ScriptListFilters = { state: null, caseId: null, revisionState: null };

/** Reads the list filters from the URL; anything the server would refuse is ignored. */
export function filtersFromParams(params: ParamMap): ScriptListFilters {
  const state = params.get(SCRIPT_QUERY.state);
  const caseId = params.get(SCRIPT_QUERY.caseId);
  const revision = params.get(SCRIPT_QUERY.revision);
  return {
    state: state !== null && STATES.includes(state) ? (state as ScriptStateFilter) : null,
    caseId: caseId !== null && UUID.test(caseId) ? caseId : null,
    revisionState:
      revision !== null && REVISIONS.includes(revision) ? (revision as ScriptRevisionFilter) : null,
  };
}

/** The script the URL opens. Only an id is accepted, since it becomes a request path segment. */
export function openScriptFromParams(params: ParamMap): string | null {
  const scriptId = params.get(SCRIPT_QUERY.script);
  return scriptId !== null && UUID.test(scriptId) ? scriptId : null;
}

/** True when both filters select the same list. */
export function sameFilters(left: ScriptListFilters, right: ScriptListFilters): boolean {
  return (
    left.state === right.state &&
    left.caseId === right.caseId &&
    left.revisionState === right.revisionState
  );
}

/** The history state entry the list page writes for `projectId` and `filters`. */
export function scriptListHistoryState(
  projectId: string,
  filters: ScriptListFilters,
  place: ScriptListPlace,
): { scriptList: ScriptListPlace & { filters: ScriptListFilters } } {
  return {
    scriptList: {
      projectId,
      page: place.page,
      pageSize: place.pageSize,
      cursors: place.cursors,
      filters,
    },
  };
}

type StoredPlace = ScriptListPlace & { filters?: unknown };

function storedFilters(value: unknown): ScriptListFilters | null {
  if (typeof value !== 'object' || value === null) return null;
  const candidate = value as Partial<ScriptListFilters>;
  const state = candidate.state ?? null;
  const caseId = candidate.caseId ?? null;
  const revisionState = candidate.revisionState ?? null;
  if (state !== null && (typeof state !== 'string' || !STATES.includes(state))) return null;
  if (
    revisionState !== null &&
    (typeof revisionState !== 'string' || !REVISIONS.includes(revisionState))
  )
    return null;
  if (caseId !== null && (typeof caseId !== 'string' || !UUID.test(caseId))) return null;
  return {
    state: state as ScriptStateFilter,
    caseId,
    revisionState: revisionState as ScriptRevisionFilter,
  };
}

/**
 * The place a history entry was showing for `projectId` under `filters`. History state is
 * untrusted and a different project or filter set has a different list, so anything else is null.
 */
export function listPlaceOf(
  state: unknown,
  projectId: string,
  filters: ScriptListFilters,
): ScriptListPlace | null {
  if (typeof state !== 'object' || state === null || !('scriptList' in state)) return null;
  const kept = state.scriptList as Partial<StoredPlace> | null;
  if (typeof kept !== 'object' || kept === null || kept.projectId !== projectId) return null;
  const keptFilters = storedFilters(kept.filters);
  if (keptFilters === null || !sameFilters(keptFilters, filters)) return null;
  const { page, pageSize, cursors } = kept;
  if (typeof page !== 'number' || !Number.isInteger(page) || page < 1) return null;
  if (
    typeof pageSize !== 'number' ||
    !(SCRIPT_LIST_PAGE_SIZES as readonly number[]).includes(pageSize)
  )
    return null;
  if (!Array.isArray(cursors) || cursors.length < page) return null;
  const readable = cursors.every((cursor) => cursor === null || typeof cursor === 'string');
  return readable ? { projectId, page, pageSize, cursors } : null;
}
