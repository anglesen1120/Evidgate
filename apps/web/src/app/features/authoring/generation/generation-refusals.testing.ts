// Every refusal a create request can answer with, and the blocking state each one must reach.
// Spec-only.
import type { ApiError } from '../../../core/http/api-error';
import type { BlockingKind } from './generation-models';

interface RefusalCase {
  readonly name: string;
  readonly failure: Partial<ApiError>;
  readonly kind: BlockingKind;
}

const REASON_REFUSALS: readonly (readonly [string, BlockingKind, string])[] = [
  ['input_not_found', 'input_not_found', '/intake_id'],
  ['image_input_not_supported', 'image_input_not_supported', '/input'],
  ['input_state_invalid', 'input_state_invalid', '/intake_id'],
  ['feature_node_mismatch', 'feature_node_mismatch', '/feature_node_id'],
  ['feature_node_not_found', 'feature_node_not_found', '/feature_node_id'],
  ['parent_kind_invalid', 'parent_kind_invalid', '/parent_id'],
  ['required', 'items_required', '/checklist_item_ids'],
  ['too_many_items', 'items_too_many', '/checklist_item_ids'],
  ['duplicate', 'items_duplicate', '/checklist_item_ids'],
  ['checklist_item_not_found', 'item_not_found', '/checklist_item_ids/0'],
  ['checklist_item_retired', 'item_retired', '/checklist_item_ids/0'],
  ['profile_not_found', 'profile_not_found', '/role_profile_ref'],
  ['profile_retired', 'profile_retired', '/role_profile_ref'],
  ['output_kind_not_allowed', 'output_kind_not_allowed', '/role_profile_ref'],
  ['input_too_large', 'input_too_large', '/requirement'],
  ['not_supported', 'not_supported', '/extra'],
];

export const REFUSAL_CASES: readonly RefusalCase[] = [
  {
    name: 'ai_credit_exhausted',
    kind: 'credits_exhausted',
    failure: {
      status: 429,
      kind: 'rate_limited',
      code: 'quota_exceeded',
      retryable: false,
      details: [{ path: 'healing', reason: 'ai_credit_exhausted' }],
    },
  },
  {
    name: 'healing_provider_not_approved',
    kind: 'healing_provider_not_approved',
    failure: {
      status: 403,
      kind: 'forbidden',
      code: 'healing_provider_not_approved',
      retryable: false,
    },
  },
  {
    name: 'healing_unavailable',
    kind: 'healing_unavailable',
    failure: { status: 503, kind: 'unavailable', code: 'healing_unavailable', retryable: false },
  },
  {
    name: 'routing_unconfigured',
    kind: 'routing_unconfigured',
    failure: {
      status: 503,
      kind: 'unavailable',
      code: 'unavailable',
      retryable: false,
      details: [{ path: '/routing', reason: 'routing_unconfigured' }],
    },
  },
  {
    name: 'idempotency_conflict',
    kind: 'idempotency_conflict',
    failure: { status: 409, kind: 'conflict', code: 'idempotency_conflict', retryable: false },
  },
  ...REASON_REFUSALS.map(([name, kind, path]) => ({
    name,
    kind,
    failure: {
      status: 422,
      kind: 'validation',
      code: 'request_invalid',
      retryable: false,
      details: [{ path, reason: name }],
    } satisfies Partial<ApiError>,
  })),
];
