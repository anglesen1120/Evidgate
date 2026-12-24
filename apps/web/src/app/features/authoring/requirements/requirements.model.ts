import type {
  CreateRequirementRequest,
  RequirementCoverageResponse,
  RequirementDetailDto,
  RequirementListItemDto,
  UpdateRequirementRequest,
} from '@evidgate/sdk';
import { EDITOR_READ, EDITOR_WRITE } from '../editor/editor.model';

export const REQUIREMENTS_READ = EDITOR_READ;
export const REQUIREMENTS_WRITE = EDITOR_WRITE;
export const REQUIREMENTS_PAGE_SIZE = 20;
export const REQUIREMENTS_PAGE_SIZES: readonly number[] = [20, 50, 100];
export type RequirementKind = RequirementListItemDto['kind'];
export type RequirementPanel = 'editor' | 'history' | 'links' | 'coverage';
export type RequirementBrowseView = 'list' | 'tree';
const REQUIREMENT_PANELS: readonly RequirementPanel[] = ['editor', 'history', 'links', 'coverage'];

export function requirementPanel(value: string | null): RequirementPanel {
  return REQUIREMENT_PANELS.find((panel) => panel === value) ?? 'editor';
}
export interface RequirementScope {
  readonly orgId: string;
  readonly projectId: string;
}
export type RequirementDraft = Pick<
  RequirementDetailDto,
  'kind' | 'title' | 'body' | 'external_ref' | 'feature_node_id' | 'parent_requirement_id'
> & {
  readonly reason: string;
};
export type RequirementSaveResult =
  | { readonly kind: 'created'; readonly requirementId: string; readonly versionNo: number }
  | { readonly kind: 'saved'; readonly versionNo: number }
  | { readonly kind: 'unchanged' }
  /** Held back by the server's Retry-After; nothing was sent. */
  | { readonly kind: 'waiting'; readonly retryAfterSeconds: number }
  /** The write landed after the visitor had already moved to another requirement. */
  | { readonly kind: 'abandoned' }
  | { readonly kind: 'refused' };

export const REQUIREMENT_KINDS: readonly RequirementKind[] = [
  'user_story',
  'acceptance_criterion',
  'epic',
  'spec_section',
  'other',
];

export function requirementDraft(
  view?: RequirementDetailDto,
  parent: string | null = null,
): RequirementDraft {
  return {
    kind: view?.kind ?? 'user_story',
    title: view?.title ?? '',
    body: view?.body ?? '',
    external_ref: view?.external_ref ?? null,
    feature_node_id: view?.feature_node_id ?? null,
    parent_requirement_id: view ? view.parent_requirement_id : parent,
    reason: '',
  };
}

/** Only changed fields are sent: an omitted field is unchanged, `null` clears it. */
export function requirementPatch(
  draft: RequirementDraft,
  baseline: RequirementDetailDto,
): UpdateRequirementRequest {
  return {
    ...(draft.kind === baseline.kind ? {} : { kind: draft.kind }),
    ...(draft.title === baseline.title ? {} : { title: draft.title }),
    ...(draft.body === baseline.body ? {} : { body: draft.body }),
    ...(draft.external_ref === baseline.external_ref ? {} : { external_ref: draft.external_ref }),
    ...(draft.feature_node_id === baseline.feature_node_id
      ? {}
      : { feature_node_id: draft.feature_node_id }),
    ...(draft.parent_requirement_id === baseline.parent_requirement_id
      ? {}
      : { parent_requirement_id: draft.parent_requirement_id }),
  };
}

export function requirementCreate(draft: RequirementDraft): CreateRequirementRequest {
  return { ...draft, reason: draft.reason || null };
}

export function sameRequirementScope(
  a: RequirementScope | undefined,
  b: RequirementScope | undefined,
): boolean {
  return a?.orgId === b?.orgId && a?.projectId === b?.projectId;
}

const RESULT_COUNT_KEYS = [
  'total',
  'passed',
  'failed',
  'blocked',
  'skipped',
  'not_executed',
] as const;
const RESULT_STATUSES: readonly string[] = ['passed', 'failed', 'blocked', 'skipped'];

function knownResultCounts(counts: unknown): boolean {
  if (typeof counts !== 'object' || counts === null) return false;
  const row = counts as Record<string, unknown>;
  return RESULT_COUNT_KEYS.every((key) => Number.isInteger(row[key]) && Number(row[key]) >= 0);
}

function knownCaseResult(entry: RequirementCoverageResponse['cases'][number]): boolean {
  switch (String(entry.result_availability)) {
    case 'not_executed':
      return entry.latest_result === null;
    case 'recorded':
      return RESULT_STATUSES.includes(String(entry.latest_result?.status));
    default:
      return false;
  }
}

/**
 * Only the shape that carries closed-run results is accepted. A missing count, an unknown
 * availability or status, or a result that contradicts its availability is never read as zero or
 * a pass: the caller refuses the whole response.
 */
export function coverageHasUnknownResult(response: RequirementCoverageResponse): boolean {
  return !(
    response.result_source_available === true &&
    knownResultCounts(response.result_counts) &&
    response.cases.every(knownCaseResult)
  );
}
