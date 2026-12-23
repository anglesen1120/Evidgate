// Fixtures shared by the review and case stage specs. Spec-only.
import { computed, signal } from '@angular/core';
import type {
  ChecklistItemDto,
  GenerationDetailDto,
  GenerationOutputRef,
  ManualCaseDetailDto,
} from '@evidgate/sdk';

import { ApiRequestError, type ApiError } from '../../../core/http/api-error';

export const PROJECT = '018f0000-0000-7000-8000-000000000011';
export const RUN = '018f0000-0000-7000-8000-0000b7421007';

export function apiFailure(overrides: Partial<ApiError> = {}): ApiRequestError {
  return new ApiRequestError({
    kind: 'unavailable',
    status: 503,
    code: 'unavailable',
    message: 'failed',
    requestId: 'r1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
    ...overrides,
  });
}

export function outputRef(
  entityKind: GenerationOutputRef['entity_kind'],
  entityId: string,
  versionNo = 1,
): GenerationOutputRef {
  return {
    entity_kind: entityKind,
    entity_id: entityId,
    version_id: `v-${entityId}`,
    version_no: versionNo,
    state: 'draft',
    priority_flagged: false,
  };
}

export function detailWith(
  refs: GenerationOutputRef[],
  overrides: Partial<GenerationDetailDto> = {},
): GenerationDetailDto {
  return {
    generation_id: RUN,
    version: 1,
    action: 'checklist',
    state: 'succeeded',
    outcome_code: 'ok',
    progress: { stage: 'validate', eta_class: null },
    cache_hit: false,
    cost_micro: 1_150_000,
    created_at: '2026-12-23T00:00:00Z',
    started_at: null,
    finished_at: null,
    ai_run_id: null,
    ai_settings_ref: { code: 'general-en', source: 'default', version_no: 0 },
    role_profile_ref: { code: 'qa', source: 'seed', version_no: 1 },
    prompt_version: 'checklist.2026-12',
    output_schema_version: 'checklist.v1',
    model: 'fixture-model',
    model_tier: 'small',
    input_hash: 'h1',
    output_refs: refs,
    accepted_refs: [],
    ...overrides,
  };
}

export function checklistItem(
  id: string,
  overrides: Partial<ChecklistItemDto> = {},
): ChecklistItemDto {
  return {
    item_id: id,
    node_id: 'node-1',
    title: `Title ${id}`,
    description: null,
    priority: 'high',
    state: 'draft',
    source: 'ai',
    position: 1,
    version: 1,
    ...overrides,
  };
}

export function manualCase(
  id: string,
  overrides: Partial<ManualCaseDetailDto> = {},
): ManualCaseDetailDto {
  return {
    case_id: id,
    code: `CASE-${id}`,
    checklist_item_id: 'c1',
    node_id: 'node-1',
    title: `Case ${id}`,
    description: null,
    precondition: 'Signed in',
    steps: [{ no: 1, action: 'Open the cart', expected: 'The total is shown' }],
    priority: 'medium',
    state: 'draft',
    version: 1,
    created_at: '2026-12-23T00:00:00Z',
    updated_at: '2026-12-23T00:00:00Z',
    ...overrides,
  };
}

export function sessionStub(permissions: readonly string[]) {
  return {
    currentProject: signal({ id: PROJECT, org_id: 'org-1' }),
    currentOrg: signal({ id: 'org-1' }),
    has: (permission: string) => permissions.includes(permission),
  };
}

export function narrowStub(narrow: boolean) {
  const desktop = signal(!narrow);
  return {
    canMutate: desktop,
    narrow: computed(() => !desktop()),
    allowsMutation: () => desktop(),
  };
}
