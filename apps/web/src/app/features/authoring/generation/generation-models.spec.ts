import type { GenerationEstimateResponse } from '@evidgate/sdk';

import { type ApiError } from '../../../core/http/api-error';
import {
  blockingOf,
  contentSignature,
  displayCostMicro,
  estimateBlocking,
  inputBlocking,
  inputSignature,
  type GenerationInput,
} from './generation-models';

function apiError(overrides: Partial<ApiError> = {}): ApiError {
  return {
    kind: 'validation',
    status: 422,
    code: 'request_invalid',
    message: 'refused',
    requestId: 'r1',
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...overrides,
  };
}

function estimate(overrides: Partial<GenerationEstimateResponse> = {}): GenerationEstimateResponse {
  return {
    model_tier: 'small',
    cache_hit: false,
    credit_cost_micro: 500,
    credits_available_micro: 2_000,
    cap_blocked: false,
    opt_in: 'on',
    output_kind: 'checklist',
    output_schema_version: '1',
    ...overrides,
  };
}

function input(overrides: Partial<GenerationInput> = {}): GenerationInput {
  return {
    requirement: 'Requirement text',
    featureNodeId: 'node-1',
    outputKind: 'checklist',
    selectedItemIds: [],
    requirementIds: [],
    goneRequirementIndex: null,
    document: null,
    attachmentPending: false,
    roleProfile: null,
    runNote: '',
    ...overrides,
  };
}

describe('generation models', () => {
  it('requires no text beside a document and blocks while an attachment is unsettled', () => {
    const document = { artifactId: 'a1', kind: 'pdf' as const };
    expect(inputBlocking(input({ requirement: '', document }))).toBeNull();
    expect(inputBlocking(input({ attachmentPending: true, document }))?.kind).toBe(
      'attachment_pending',
    );
    expect(inputSignature(input({ document }))).not.toBe(inputSignature(input()));
    // The document replaces the typed text, so editing it keeps the estimate.
    expect(inputSignature(input({ document, requirement: 'other' }))).toBe(
      inputSignature(input({ document })),
    );
  });
  it('gives cache_hit cost 0, keeps real server numbers, and never invents 0 for a missing cost', () => {
    expect(displayCostMicro(estimate({ cache_hit: true, credit_cost_micro: 99 }))).toBe(0);
    expect(displayCostMicro(estimate({ credit_cost_micro: 500 }))).toBe(500);
    expect(displayCostMicro(estimate({ credit_cost_micro: Number.NaN }))).toBeNull();
  });

  it.each([
    [{ opt_in: 'off' as const }, 'opt_in_off'],
    [{ opt_in: 'pending' as const }, 'opt_in_pending'],
    [{ opt_in: 'unavailable' as const }, 'opt_in_unavailable'],
    [{ cap_blocked: true }, 'cap_blocked'],
    [{ credit_cost_micro: Number.NaN }, 'cost_unavailable'],
    [{ credits_available_micro: null, cap_blocked: true }, 'balance_unavailable'],
    [{ credits_available_micro: 0, cap_blocked: true }, 'credits_exhausted'],
    [{ credits_available_micro: 499, cap_blocked: true }, 'credits_exhausted'],
  ])('blocks the estimate for %o as %s', (overrides, kind) => {
    expect(estimateBlocking(estimate(overrides))?.kind).toBe(kind);
  });

  it('accepts a balance that exactly pays the cost', () => {
    expect(estimateBlocking(estimate({ credits_available_micro: 500 }))).toBeNull();
  });

  it('accepts a healthy estimate and a cache hit with no displayed balance', () => {
    expect(estimateBlocking(estimate())).toBeNull();
    expect(
      estimateBlocking(estimate({ cache_hit: true, credits_available_micro: null })),
    ).toBeNull();
  });

  it('maps each estimate or create refusal to its own typed blocking state', () => {
    const cases: [ApiError, string][] = [
      [
        apiError({ kind: 'forbidden', status: 403, code: 'forbidden' }),
        'missing_generate_permission',
      ],
      [
        apiError({ details: [{ path: '/checklist_item_ids', reason: 'required' }] }),
        'items_required',
      ],
      [
        apiError({ details: [{ path: '/checklist_item_ids', reason: 'too_many_items' }] }),
        'items_too_many',
      ],
      [
        apiError({ details: [{ path: '/checklist_item_ids', reason: 'duplicate' }] }),
        'items_duplicate',
      ],
      [
        apiError({
          details: [{ path: '/checklist_item_ids/2', reason: 'checklist_item_not_found' }],
        }),
        'item_not_found',
      ],
      [
        apiError({
          details: [{ path: '/checklist_item_ids/0', reason: 'checklist_item_retired' }],
        }),
        'item_retired',
      ],
      [
        apiError({ details: [{ path: '/role_profile_ref', reason: 'profile_not_found' }] }),
        'profile_not_found',
      ],
      [
        apiError({ details: [{ path: '/role_profile_ref', reason: 'profile_retired' }] }),
        'profile_retired',
      ],
      [
        apiError({ details: [{ path: '/role_profile_ref', reason: 'output_kind_not_allowed' }] }),
        'output_kind_not_allowed',
      ],
      [
        apiError({ details: [{ path: '/intake_id', reason: 'input_not_found' }] }),
        'input_not_found',
      ],
      [
        apiError({ details: [{ path: '/feature_node_id', reason: 'feature_node_mismatch' }] }),
        'feature_node_mismatch',
      ],
      [
        apiError({ details: [{ path: '/run_note', reason: 'not_supported' }] }),
        'note_not_supported',
      ],
      [
        apiError({ details: [{ path: '/checklist_item_ids/0', reason: 'draft_edited' }] }),
        'draft_edited',
      ],
      [
        apiError({ details: [{ path: '/checklist_item_ids/0', reason: 'item_has_cases' }] }),
        'item_has_cases',
      ],
      [apiError({ details: [{ path: '/manual_case_ids', reason: 'mixed_kinds' }] }), 'mixed_kinds'],
      [
        apiError({ details: [{ path: '/target_language', reason: 'language_not_enabled' }] }),
        'language_not_enabled',
      ],
      [
        apiError({ details: [{ path: '/manual_case_ids/0', reason: 'manual_case_not_found' }] }),
        'manual_case_not_found',
      ],
      [
        apiError({ details: [{ path: '/checklist_item_ids/1', reason: 'masked_value' }] }),
        'masked_value',
      ],
      [
        apiError({ kind: 'forbidden', status: 403, code: 'healing_provider_not_approved' }),
        'healing_provider_not_approved',
      ],
      [
        apiError({ kind: 'unavailable', status: 503, code: 'healing_unavailable' }),
        'healing_unavailable',
      ],
      [
        apiError({
          kind: 'rate_limited',
          status: 429,
          code: 'quota_exceeded',
          retryAfterSeconds: 30,
        }),
        'credits_exhausted',
      ],
      [
        apiError({
          kind: 'unavailable',
          status: 503,
          code: 'unavailable',
          details: [{ path: '/routing', reason: 'routing_unconfigured' }],
        }),
        'routing_unconfigured',
      ],
      [apiError({ kind: 'unavailable', status: 503, code: 'unavailable' }), 'gateway_unavailable'],
      [
        apiError({ kind: 'conflict', status: 409, code: 'idempotency_conflict' }),
        'idempotency_conflict',
      ],
      [
        apiError({
          kind: 'conflict',
          status: 409,
          code: 'invalid_transition',
          details: [{ path: '/refs/0/entity_id', reason: 'not_a_draft' }],
        }),
        'not_a_draft',
      ],
      [
        apiError({ details: [{ path: '/refs/0/entity_id', reason: 'not_in_generation' }] }),
        'not_in_generation',
      ],
    ];
    for (const [error, kind] of cases) {
      expect(blockingOf(error).kind, error.code).toBe(kind);
    }
  });

  it('keeps the raw reason of an unknown refusal and the Retry-After of a rate limit', () => {
    const unknown = blockingOf(
      apiError({ details: [{ path: '/checklist_item_ids', reason: 'brand_new_reason' }] }),
    );
    expect(unknown).toMatchObject({ kind: 'unknown_refusal', code: 'brand_new_reason' });
    const limited = blockingOf(
      apiError({
        kind: 'rate_limited',
        status: 429,
        code: 'quota_exceeded',
        retryAfterSeconds: 30,
      }),
    );
    expect(limited.retryAfterSeconds).toBe(30);
  });

  it('reads a 429 as used-up credit only for the quota and credit refusals', () => {
    const limited = (overrides: Partial<ApiError>) =>
      blockingOf(apiError({ kind: 'rate_limited', status: 429, ...overrides })).kind;
    expect(limited({ code: 'quota_exceeded' })).toBe('credits_exhausted');
    expect(
      limited({ code: 'limit', details: [{ path: 'healing', reason: 'ai_credit_exhausted' }] }),
    ).toBe('credits_exhausted');
    expect(limited({ code: 'rate_limited' })).toBe('rate_limited');
  });

  it.each(['empty_input', 'invalid_text', 'secret_value_detected', 'size_limit_exceeded'])(
    'gives the intake refusal %s its own state',
    (reason) => {
      const refusal = blockingOf(apiError({ details: [{ path: '/text', reason }] }));
      expect(refusal).toMatchObject({ kind: reason, code: reason });
    },
  );

  it('classifies incomplete input before any request, with 10 items as the inclusive maximum', () => {
    expect(inputBlocking(input({ requirement: '   ' }))?.kind).toBe('empty_requirement');
    expect(inputBlocking(input({ featureNodeId: null }))?.kind).toBe('missing_feature_node');
    const caseInput = (ids: string[]) =>
      inputBlocking(input({ outputKind: 'test_case', selectedItemIds: ids }));
    expect(caseInput([])?.kind).toBe('items_required');
    expect(caseInput(['a', 'a'])?.kind).toBe('items_duplicate');
    expect(caseInput(Array.from({ length: 11 }, (_, i) => `i${i}`))?.kind).toBe('items_too_many');
    expect(caseInput(Array.from({ length: 10 }, (_, i) => `i${i}`))).toBeNull();
    expect(caseInput(['a'])).toBeNull();
  });

  it('changes the input signature on any input edit, and ignores item order', () => {
    const base = input({ outputKind: 'test_case', selectedItemIds: ['a', 'b'] });
    expect(inputSignature({ ...base, selectedItemIds: ['b', 'a'] })).toBe(inputSignature(base));
    expect(inputSignature({ ...base, selectedItemIds: ['a'] })).not.toBe(inputSignature(base));
    expect(inputSignature({ ...base, outputKind: 'checklist' })).not.toBe(inputSignature(base));
    expect(inputSignature({ ...input({ requirement: 'other' }), requirement: 'other' })).not.toBe(
      inputSignature(input()),
    );
    expect(inputSignature({ ...base, featureNodeId: null })).not.toBe(inputSignature(base));
    const roleProfile = { profile_id: 'p1', version_no: 2, source: 'custom' as const };
    expect(inputSignature({ ...base, roleProfile })).not.toBe(inputSignature(base));
    expect(inputSignature({ ...base, roleProfile, runNote: 'note' })).not.toBe(
      inputSignature({ ...base, roleProfile }),
    );
    expect(contentSignature({ ...base, roleProfile, runNote: 'note' })).toBe(
      contentSignature(base),
    );
  });

  it.each([
    ['/requirement_ids', 'required', 'requirements_required', undefined],
    ['/requirement_ids', 'too_many_items', 'requirements_too_many', undefined],
    ['/requirement_ids/3', 'duplicate', 'requirements_duplicate', 3],
    ['/requirement_ids/0', 'requirement_not_found', 'requirement_not_found', 0],
    ['/bug_id', 'mixed_sources', 'mixed_sources', undefined],
    ['/feature_node_id', 'required', 'missing_feature_node', undefined],
  ])('names the source refusal at %s (%s)', (path, reason, kind, index) => {
    const blocking = blockingOf(apiError({ details: [{ path, reason }] }));

    expect(blocking.kind).toBe(kind);
    expect(blocking.requirementIndex).toBe(index);
  });

  it('keeps an unknown reason at the run note path tied to the note', () => {
    expect(
      blockingOf(apiError({ details: [{ path: '/run_note', reason: 'brand_new_reason' }] })),
    ).toMatchObject({ kind: 'unknown_refusal', code: 'brand_new_reason', field: 'run_note' });
  });
});
