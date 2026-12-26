// Pure types and rules of the generation flow: what blocks an AI request, how a create refusal
// is reduced to one typed state, and the input signature an estimate and confirmation bind to.
// Nothing here calls the API or reads a signal.
import type {
  CreateGenerationRequest,
  GenerationDetailDto,
  GenerationEstimateResponse,
  GenerationOutputRef,
  GenerationRoleProfileRef,
} from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';
import type { IntakeDocumentKind } from './generation-attachment-models';

export type OutputKind = 'checklist' | 'test_case';

/** Minimum and maximum live checklist items one test-case generation may name. */
export const MIN_TEST_CASE_ITEMS = 1;
export const MAX_TEST_CASE_ITEMS = 10;

/** Most saved requirements one checklist run may name. */
export const MAX_REQUIREMENTS = 20;

/**
 * Every distinct reason the flow blocks, one member per state the UI renders. A create refusal is
 * its own member, so the exact reason the server named is never folded into a generic failure.
 */
export type BlockingKind =
  | 'missing_generate_permission'
  | 'missing_write_permission'
  | 'narrow_read_only'
  | 'empty_requirement'
  | 'attachment_pending'
  | 'missing_feature_node'
  | 'items_required'
  | 'items_too_many'
  | 'items_duplicate'
  | 'item_not_found'
  | 'item_retired'
  | 'opt_in_off'
  | 'opt_in_pending'
  | 'opt_in_unavailable'
  | 'credits_exhausted'
  | 'rate_limited'
  | 'cap_blocked'
  | 'estimate_unreadable'
  | 'cost_unavailable'
  | 'balance_unavailable'
  | 'healing_provider_not_approved'
  | 'healing_unavailable'
  | 'routing_unconfigured'
  | 'idempotency_conflict'
  | 'gateway_unavailable'
  | 'intake_rejected'
  | 'intake_unreadable'
  | 'empty_input'
  | 'invalid_text'
  | 'secret_value_detected'
  | 'size_limit_exceeded'
  | 'profile_not_found'
  | 'profile_retired'
  | 'output_kind_not_allowed'
  | 'profile_invalid'
  | 'profile_secret'
  | 'profile_redaction'
  | 'note_too_long'
  | 'note_invalid_text'
  | 'note_secret'
  | 'note_redaction'
  | 'note_not_supported'
  | 'input_not_found'
  | 'image_input_not_supported'
  | 'input_state_invalid'
  | 'feature_node_mismatch'
  | 'feature_node_not_found'
  | 'parent_kind_invalid'
  | 'input_too_large'
  | 'not_supported'
  | 'not_a_draft'
  | 'not_in_generation'
  | 'draft_edited'
  | 'item_has_cases'
  | 'mixed_kinds'
  | 'language_not_enabled'
  | 'manual_case_not_found'
  | 'masked_value'
  | 'requirement_not_found'
  | 'requirements_required'
  | 'requirements_too_many'
  | 'requirements_duplicate'
  | 'mixed_sources'
  | 'unknown_refusal';

/** A blocking state plus the machine code the server sent, kept as text for the code field. */
export interface Blocking {
  readonly kind: BlockingKind;
  /** The refusal's own code or reason when the server named one, else null. */
  readonly code: string | null;
  /** `Retry-After` in whole seconds when the answer carried one. */
  readonly retryAfterSeconds: number | null;
  /** The role-text control the refusal belongs to, when it names one. */
  readonly field?: SelectionField;
  /** Which picked requirement the answer named, in the order they were sent. */
  readonly requirementIndex?: number;
}

export type SelectionField = 'role_profile' | 'run_note';

/** `cache_hit` reuses validated output at zero credits; every other cost is the server's number. */
export function displayCostMicro(estimate: GenerationEstimateResponse): number | null {
  if (estimate.cache_hit) return 0;
  return Number.isFinite(estimate.credit_cost_micro) ? estimate.credit_cost_micro : null;
}

/**
 * What the estimate itself says blocks a confirmation. Request refusals and transport failures
 * arrive as a failed estimate and are classified from the error instead. The server raises
 * `cap_blocked` whenever the balance cannot be read or cannot pay the cost, so those two more
 * exact states are read first.
 */
export function estimateBlocking(estimate: GenerationEstimateResponse): Blocking | null {
  if (estimate.opt_in === 'off') return blocked('opt_in_off', null);
  if (estimate.opt_in === 'pending') return blocked('opt_in_pending', null);
  if (estimate.opt_in === 'unavailable') return blocked('opt_in_unavailable', null);
  const cost = displayCostMicro(estimate);
  if (cost === null) return blocked('cost_unavailable', null);
  if (!estimate.cache_hit) {
    const available = estimate.credits_available_micro;
    if (available === null) return blocked('balance_unavailable', null);
    if (available < cost) return blocked('credits_exhausted', null);
  }
  return estimate.cap_blocked ? blocked('cap_blocked', null) : null;
}

function blocked(kind: BlockingKind, code: string | null): Blocking {
  return { kind, code, retryAfterSeconds: null };
}

const REFUSAL_BY_REASON: Readonly<Record<string, BlockingKind>> = {
  input_not_found: 'input_not_found',
  image_input_not_supported: 'image_input_not_supported',
  input_state_invalid: 'input_state_invalid',
  feature_node_mismatch: 'feature_node_mismatch',
  feature_node_not_found: 'feature_node_not_found',
  parent_kind_invalid: 'parent_kind_invalid',
  input_too_large: 'input_too_large',
  not_supported: 'not_supported',
  not_in_generation: 'not_in_generation',
  draft_edited: 'draft_edited',
  item_has_cases: 'item_has_cases',
  mixed_kinds: 'mixed_kinds',
  language_not_enabled: 'language_not_enabled',
  manual_case_not_found: 'manual_case_not_found',
  masked_value: 'masked_value',
  empty_input: 'empty_input',
  invalid_text: 'invalid_text',
  secret_value_detected: 'secret_value_detected',
  size_limit_exceeded: 'size_limit_exceeded',
};

const ITEM_REASON_BY_PATH: Readonly<Record<string, BlockingKind>> = {
  required: 'items_required',
  too_many_items: 'items_too_many',
  duplicate: 'items_duplicate',
  checklist_item_not_found: 'item_not_found',
  checklist_item_retired: 'item_retired',
};

/** A reason at the role profile or note path means something else than the same word elsewhere. */
const SELECTION_REFUSALS: Readonly<
  Record<
    string,
    {
      readonly field: SelectionField;
      readonly reasons: Readonly<Record<string, BlockingKind>>;
    }
  >
> = {
  '/role_profile_ref': {
    field: 'role_profile',
    reasons: {
      profile_not_found: 'profile_not_found',
      profile_retired: 'profile_retired',
      output_kind_not_allowed: 'output_kind_not_allowed',
      required: 'profile_invalid',
      invalid: 'profile_invalid',
      secret_value_detected: 'profile_secret',
      redaction_blocked: 'profile_redaction',
    },
  },
  '/run_note': {
    field: 'run_note',
    reasons: {
      too_long: 'note_too_long',
      invalid_text: 'note_invalid_text',
      secret_value_detected: 'note_secret',
      redaction_blocked: 'note_redaction',
      not_supported: 'note_not_supported',
      role_profile_required: 'note_not_supported',
    },
  },
};

function selectionBlocking(error: ApiError): Blocking | null {
  for (const { path, reason } of error.details) {
    const refusal = path === undefined ? undefined : SELECTION_REFUSALS[path];
    if (refusal === undefined) continue;
    return {
      kind: refusal.reasons[reason] ?? 'unknown_refusal',
      code: reason,
      retryAfterSeconds: error.retryAfterSeconds,
      field: refusal.field,
    };
  }
  return null;
}

/**
 * Reduces one failed estimate or create to its typed blocking state. A 422 reason is read from
 * `details` (role profile and note paths, then item paths); a known envelope code or transport
 * kind maps to its own state; anything unrecognized stays `unknown_refusal` with the raw code.
 */
export function blockingOf(error: ApiError, fallback: BlockingKind = 'unknown_refusal'): Blocking {
  const retryAfterSeconds = error.retryAfterSeconds;
  if (error.code === 'healing_provider_not_approved') {
    return { kind: 'healing_provider_not_approved', code: error.code, retryAfterSeconds };
  }
  if (error.code === 'healing_unavailable') {
    return { kind: 'healing_unavailable', code: error.code, retryAfterSeconds };
  }
  if (error.code === 'idempotency_conflict') {
    return { kind: 'idempotency_conflict', code: error.code, retryAfterSeconds };
  }
  // Accept answers this as a 409, not a 422, so the reason is read before the status kinds.
  if (error.details.some((detail) => detail.reason === 'not_a_draft')) {
    return { kind: 'not_a_draft', code: 'not_a_draft', retryAfterSeconds };
  }
  if (error.kind === 'forbidden') {
    return { kind: 'missing_generate_permission', code: error.code, retryAfterSeconds };
  }
  if (error.kind === 'validation') {
    const source = sourceBlocking(error);
    if (source !== null) return source;
    const selection = selectionBlocking(error);
    if (selection !== null) return selection;
    const reason = refusalReason(error);
    if (reason !== null) {
      const kind = refusedKind(reason);
      return { kind, code: reason, retryAfterSeconds };
    }
  }
  if (error.kind === 'rate_limited') {
    // A 429 is also a plain burst limit; only the credit and quota refusals mean "used up".
    const exhausted =
      error.code === 'quota_exceeded' ||
      error.details.some((detail) => detail.reason === 'ai_credit_exhausted');
    const kind = exhausted ? 'credits_exhausted' : 'rate_limited';
    return { kind, code: error.code, retryAfterSeconds };
  }
  if (error.kind === 'unavailable') {
    const routing = error.details.find((detail) => detail.path === '/routing');
    if (routing !== undefined) {
      return { kind: 'routing_unconfigured', code: routing.reason, retryAfterSeconds };
    }
    return { kind: 'gateway_unavailable', code: error.code, retryAfterSeconds };
  }
  return { kind: fallback, code: error.code, retryAfterSeconds };
}

const REQUIREMENT_REFUSALS: Readonly<Record<string, BlockingKind>> = {
  requirement_not_found: 'requirement_not_found',
  required: 'requirements_required',
  too_many_items: 'requirements_too_many',
  duplicate: 'requirements_duplicate',
  not_supported: 'not_supported',
};

/** Refusals of the sources: the same words mean something else on the checklist items. */
function sourceBlocking(error: ApiError): Blocking | null {
  const retryAfterSeconds = error.retryAfterSeconds;
  for (const { path, reason } of error.details) {
    const named = /^\/requirement_ids(?:\/(\d+))?$/.exec(path ?? '');
    if (named !== null) {
      const kind = REQUIREMENT_REFUSALS[reason] ?? 'unknown_refusal';
      const index = named[1] === undefined ? {} : { requirementIndex: Number(named[1]) };
      return { kind, code: reason, retryAfterSeconds, ...index };
    }
    if (reason === 'mixed_sources')
      return { kind: 'mixed_sources', code: reason, retryAfterSeconds };
    if (path === '/feature_node_id' && reason === 'required') {
      return { kind: 'missing_feature_node', code: reason, retryAfterSeconds };
    }
  }
  return null;
}

function refusalReason(error: ApiError): string | null {
  const item = error.details.find(
    (detail) => detail.path !== undefined && detail.path.startsWith('/checklist_item_ids'),
  );
  if (item !== undefined) return item.reason;
  const first = error.details[0];
  return first === undefined ? null : first.reason;
}

function refusedKind(reason: string): BlockingKind {
  const item = ITEM_REASON_BY_PATH[reason];
  if (item !== undefined) return item;
  return REFUSAL_BY_REASON[reason] ?? 'unknown_refusal';
}

/** A scanned upload whose extracted text a checklist is generated from. */
export interface DocumentSource {
  readonly artifactId: string;
  readonly kind: IntakeDocumentKind;
}

/** The request one confirmed input asks for; `intakeId` is set for checklists only. */
export interface GenerationInput {
  readonly requirement: string;
  /** Replaces the typed text as the source of a checklist. */
  readonly document: DocumentSource | null;
  /** An upload or its check is still running. */
  readonly attachmentPending: boolean;
  readonly featureNodeId: string | null;
  readonly outputKind: OutputKind;
  readonly selectedItemIds: readonly string[];
  /** Saved requirements a checklist reads; the server pins each one's current version. */
  readonly requirementIds: readonly string[];
  /** Position of a picked requirement a re-read found gone, or null. */
  readonly goneRequirementIndex: number | null;
  /** `null` runs the platform default prompt. */
  readonly roleProfile: GenerationRoleProfileRef | null;
  /** The normalized one-run note; empty when none or without a role profile. */
  readonly runNote: string;
}

/**
 * Whether the input itself is complete. A checklist needs a settled attachment, at least one of
 * requirement text, document or saved requirement, and a feature node; test cases need 1 to 10
 * selected active items and no text.
 */
export function inputBlocking(input: GenerationInput): Blocking | null {
  if (input.outputKind === 'checklist') {
    if (input.attachmentPending) return blocked('attachment_pending', null);
    if (!hasIntakeSource(input) && input.requirementIds.length === 0) {
      return blocked('empty_requirement', null);
    }
    if (input.goneRequirementIndex !== null) {
      const gone = blocked('requirement_not_found', null);
      return { ...gone, requirementIndex: input.goneRequirementIndex };
    }
    if (input.featureNodeId === null || input.featureNodeId === '') {
      return blocked('missing_feature_node', null);
    }
    return null;
  }
  const count = input.selectedItemIds.length;
  if (count < MIN_TEST_CASE_ITEMS) return blocked('items_required', null);
  if (count > MAX_TEST_CASE_ITEMS) return blocked('items_too_many', null);
  if (new Set(input.selectedItemIds).size !== count) return blocked('items_duplicate', null);
  return null;
}

/** Typed text or a document travels as an intake; saved requirements travel by id. */
export function hasIntakeSource(input: GenerationInput): boolean {
  return input.document !== null || input.requirement.trim() !== '';
}

/** The identity of the source an intake holds: the role choice does not change it. */
export function contentSignature(input: GenerationInput): string {
  const checklist = input.outputKind === 'checklist';
  return JSON.stringify([
    input.outputKind,
    input.featureNodeId ?? '',
    checklist && input.document === null ? input.requirement : '',
    checklist ? (input.document?.artifactId ?? '') : '',
    checklist ? [] : [...input.selectedItemIds].sort(),
  ]);
}

/**
 * The identity of the exact request an estimate was computed for. Any change to the source, the
 * role profile or the note changes it, so a stale estimate or confirmation never matches.
 */
export function inputSignature(input: GenerationInput): string {
  const picked = input.outputKind === 'checklist' ? input.requirementIds : [];
  return JSON.stringify([contentSignature(input), picked, input.roleProfile, input.runNote]);
}

/** The body estimate and create send; the default prompt names no profile and takes no note. */
export function generationRequest(
  input: GenerationInput,
  intakeId: string | undefined,
): CreateGenerationRequest {
  const role =
    input.roleProfile === null
      ? {}
      : {
          role_profile_ref: input.roleProfile,
          ...(input.runNote === '' ? {} : { run_note: input.runNote }),
        };
  if (input.outputKind === 'checklist') {
    const picked = input.requirementIds;
    return {
      action: 'checklist',
      ...(intakeId === undefined ? {} : { intake_id: intakeId }),
      ...(picked.length === 0 ? {} : { requirement_ids: [...picked] }),
      ...(input.featureNodeId === null ? {} : { feature_node_id: input.featureNodeId }),
      ...role,
    };
  }
  return { action: 'test_case', checklist_item_ids: [...input.selectedItemIds], ...role };
}

/** True for a generation state the poller keeps following. */
export function isLiveState(state: GenerationDetailDto['state']): boolean {
  return state === 'queued' || state === 'running';
}

/** True when a draft ref still names a row accept may publish. */
export function isAcceptableRef(ref: GenerationOutputRef): boolean {
  return ref.state === 'draft';
}
