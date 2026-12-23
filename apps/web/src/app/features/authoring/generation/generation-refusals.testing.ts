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

/** The same reason word means something else at the role profile and note paths. */
const SELECTION_REFUSAL_CASES: readonly (readonly [string, BlockingKind, string])[] = [
  ['invalid', 'profile_invalid', '/role_profile_ref'],
  ['secret_value_detected', 'profile_secret', '/role_profile_ref'],
  ['redaction_blocked', 'profile_redaction', '/role_profile_ref'],
  ['too_long', 'note_too_long', '/run_note'],
  ['invalid_text', 'note_invalid_text', '/run_note'],
  ['secret_value_detected', 'note_secret', '/run_note'],
  ['redaction_blocked', 'note_redaction', '/run_note'],
  ['not_supported', 'note_not_supported', '/run_note'],
];

function reasonCase(name: string, reason: string, kind: BlockingKind, path: string): RefusalCase {
  return {
    name,
    kind,
    failure: {
      status: 422,
      kind: 'validation',
      code: 'request_invalid',
      retryable: false,
      details: [{ path, reason }],
    },
  };
}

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
  ...REASON_REFUSALS.map(([name, kind, path]) => reasonCase(name, name, kind, path)),
  ...SELECTION_REFUSAL_CASES.map(([reason, kind, path]) =>
    reasonCase(`${path} ${reason}`, reason, kind, path),
  ),
];
