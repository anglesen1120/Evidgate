// Contract vocabulary of the fixture-leak gate (check-no-fixture-code.mjs): data only, no logic.

/**
 * The closed enums of `contracts/openapi.yaml` that a corpus document carries under an ordinary
 * data member, as `member -> the words the contract enumerates for it`. With 09.2.1-T2 the
 * step-2 page names the CI provider (`github_actions`) in its create request and renders the
 * binding/token status words, so those strings live in production code as well; skipping the
 * members outright would also exempt every *other* word a fixture ever puts there, so the
 * exemption is per value: `ENUM_MEMBERS.get(member).has(value)` (09.2.1-T7).
 */
const MISSING_CODES = new Set([
  'missing_shard',
  'count_mismatch',
  'artifact_missing',
  'build_mismatch',
  'unknown_status',
  'setup_error',
  'stale_epoch',
  'missing_result',
  'shard_timeout',
]);

// Product vocabulary: built-in role label, shared with fixtures by design. The member roles
// screen renders these five display names for the built-in role codes, so the strings occur in
// production code and in the roles/memberships corpora. Exact per-value entries, no patterns.
const BUILTIN_ROLE_NAMES = new Set([
  'Tenant admin',
  'Release approver',
  'Test maintainer',
  'Platform operator',
  'Billing operator',
]);

// The two input media types the attachment control labels by name; the upload policy, the view and
// the signed `Content-Type` header of the upload URL carry them.
const INPUT_MEDIA_TYPES = new Set([
  'application/pdf',
  'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
]);

export const ENUM_MEMBERS = new Map([
  ['media_types', INPUT_MEDIA_TYPES],
  ['media_type', INPUT_MEDIA_TYPES],
  ['Content-Type', INPUT_MEDIA_TYPES],
  // `failure_code` of an input upload or its extraction; the generation screen maps each to a
  // sentence.
  ['failure_code', new Set(['encryption_unsupported', 'secret_rejected'])],
  ['name', BUILTIN_ROLE_NAMES],
  // `contracts/schemas/authoring-import.v1.json` `properties.format.const`, the export document's
  // discriminator; production code carries it inside longer identifiers.
  ['format', new Set(['authoring-import'])],
  // `entity_kind` enum of contracts/openapi.yaml (authoring versions); the version timeline sends
  // it on the wire, so production code carries each value.
  ['entity_kind', new Set(['feature_node', 'checklist_item', 'manual_test_case'])],
  // `target_kind` enum of AuthoringChangeListItem (openapi.yaml ~13671, ~13718); the pending
  // changes screen sends and matches it.
  ['target_kind', new Set(['checklist_item'])],
  ['provider', new Set(['github_actions'])],
  // `rerun_scope` enum of the run list item (contracts/openapi.yaml); the run list filters by it
  // and labels it, so production code carries the word.
  ['rerun_scope', new Set(['failed_subset'])],
  // Support grant scopes; the support access tab matches them to say what each one allows.
  ['scopes', new Set(['project:read', 'billing:write'])],
  [
    'status',
    new Set(['pending_verification', 'active', 'disabled', 'rotated', 'expired', 'revoked']),
  ],
  // `unavailable_reason` enum of the AI credit answer; the usage page compares and renders it.
  ['unavailable_reason', new Set(['no_ai_credit_account', 'unmetered_calls'])],
  // The report builder sends and the history and view screens match the test report's
  // `scope_kind`, so production code carries the values.
  ['scope_kind', new Set(['feature_nodes', 'requirements'])],
  // The decision body's closed vocabularies: the run decision view names them (outcome labels and
  // the nine missing-evidence codes), so production code carries the same words.
  ['outcome', new Set(['all_passed', 'has_failures', 'no_results'])],
  // `enum: [saved, default_template]` of the AI settings source (openapi.yaml); the generation run
  // record names each in words.
  ['source', new Set(['default_template'])],
  // `outcome_code` enum of the generation read (openapi.yaml); the generation screen maps each to a sentence.
  [
    'outcome_code',
    new Set([
      'blocked_kill_switch',
      'blocked_leak',
      'blocked_no_optin',
      'budget_exceeded',
      'llm_schema_violation',
    ]),
  ],
  // The AI output kinds written from stored run results: the role profile and usage screens name them.
  ['action', new Set(['release_summary', 'failure_triage'])],
  ['output_kind', new Set(['release_summary', 'failure_triage'])],
  ['allowed_output_kinds', new Set(['release_summary', 'failure_triage'])],
  ['missing', MISSING_CODES],
  // A pending-evidence reason is one of the same codes.
  ['reasons', MISSING_CODES],
  // The create-run dialog's ref kind select and the `ref.trigger_event` it sends name the
  // contract's closed vocabularies, so those words occur in production too (`pull_request`).
  // `kind` also names the authoring tree node kind: `enum: [module, feature, category,
  // sub_category]` of NodeDto (and its sibling node schemas) in contracts/openapi.yaml (~14031); the feature tree
  // page compares it, so production code carries `sub_category`.
  // `requirement_document`/`requirement_image` are the input kinds of the authoring upload routes.
  [
    'kind',
    new Set([
      'branch',
      'tag',
      'pull_request',
      'sub_category',
      'requirement_document',
      'requirement_image',
    ]),
  ],
  ['trigger_event', new Set(['push', 'pull_request', 'schedule', 'manual', 'dispatch'])],
  // The security view renders the closed SecurityEventItem.type vocabulary, so these protocol
  // words occur in production too; an unlisted type remains fixture data.
  [
    'type',
    new Set([
      'auth_failure',
      'cross_tenant_probe',
      'secret_scanner_alert',
      'kill_switch_used',
      'support_access',
    ]),
  ],
]);

/**
 * `body.error.details[].reason` is a free string in `contracts/openapi.yaml` (ErrorDetail, the
 * `reason: type: string` member), so its words are listed here from the operation prose that names
 * them; the authoring import/export screen maps each to a message. Exempt only at that trail
 * position and only for these words; any other word, or any `reason` elsewhere, stays a needle.
 */
export const ERROR_DETAIL_REASONS = new Set([
  'duplicate_key', // openapi.yaml importAuthoring prose, ~8303
  'code_conflict', // ~8303
  'value_invalid', // ~8303
  'steps_invalid', // ~8303-8305
  'invalid_text', // ~8303, ~8310
  'unsupported_format', // ~8299, ~8309, ~9516
  'unknown_parent', // importAuthoring prose, ~8303
  'case_not_found', // resolveCaseImportMapping prose, ~6233; the mapping screen maps it
  'body_too_large', // exportAuthoring prose, ~8400
  'change_already_pending', // queueAuthoringChange prose, ~7357
  // createAuthoringGeneration and intake prose; the generation screen maps each to a sentence.
  'ai_credit_exhausted',
  'checklist_item_retired',
  'input_state_invalid',
  'profile_retired',
  'routing_unconfigured',
  // applyAuthoringChanges prose; the pending changes screen maps it to a sentence.
  'target_retired',
  // Role profile reads and writes and the estimate that names a profile; both screens map each.
  'output_kind_not_allowed',
  'profile_not_found',
  'profile_quota_exceeded',
  'redaction_blocked',
  'secret_value_detected',
  'size_limit_exceeded',
]);
