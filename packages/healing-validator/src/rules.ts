// The published rule ids and reason codes. `contracts/healing/validation-reasons.json` is the
// same list for other components; a test keeps the two equal. A change to a rule's meaning
// raises the version, so a stored verdict is never re-read under a newer rule set.
export const REASON_SPEC_VERSION = 2;
/** Findings reported per judged input; the checks still name every rule that fired. */
export const MAX_FINDINGS = 100;

export const RULES = [
  { rule_id: 'input_size', reason_code: 'patch_too_large', input: 'any' },
  { rule_id: 'input_syntax', reason_code: 'input_invalid', input: 'any' },
  { rule_id: 'skip_fixme', reason_code: 'skip_fixme_injected', input: 'script' },
  { rule_id: 'force_true', reason_code: 'force_true', input: 'script' },
  { rule_id: 'catch_swallowed', reason_code: 'catch_swallowed', input: 'script' },
  { rule_id: 'business_mock', reason_code: 'business_mock', input: 'script' },
  { rule_id: 'network_check_disabled', reason_code: 'network_check_disabled', input: 'script' },
  { rule_id: 'unbounded_retry', reason_code: 'unbounded_retry', input: 'script' },
  { rule_id: 'locator_preference_order', reason_code: 'locator_preference_order', input: 'script' },
  { rule_id: 'locator_xpath', reason_code: 'locator_xpath', input: 'script' },
  { rule_id: 'locator_nth', reason_code: 'locator_nth', input: 'script' },
  { rule_id: 'locator_positional_css', reason_code: 'locator_positional_css', input: 'script' },
  { rule_id: 'locator_chain', reason_code: 'locator_chain', input: 'script' },
  { rule_id: 'locator_engine', reason_code: 'locator_engine', input: 'script' },
  { rule_id: 'closed_grammar', reason_code: 'unknown_construct', input: 'script' },
  { rule_id: 'assertion_removed', reason_code: 'assertion_removed', input: 'baseline_pair' },
  { rule_id: 'assertion_weakened', reason_code: 'assertion_weakened', input: 'baseline_pair' },
  { rule_id: 'patch_empty', reason_code: 'patch_empty', input: 'verdict' },
  { rule_id: 'base_content_mismatch', reason_code: 'base_content_mismatch', input: 'patch' },
  { rule_id: 'step_not_found', reason_code: 'step_not_found', input: 'patch' },
  { rule_id: 'step_without_locator', reason_code: 'step_without_locator', input: 'patch' },
  { rule_id: 'old_locator_mismatch', reason_code: 'old_locator_mismatch', input: 'patch' },
  { rule_id: 'old_locator_ambiguous', reason_code: 'old_locator_ambiguous', input: 'patch' },
  { rule_id: 'patch_scope', reason_code: 'patch_scope_exceeded', input: 'verdict' },
  { rule_id: 'testid_change', reason_code: 'testid_change', input: 'verdict' },
  { rule_id: 'build_config_change', reason_code: 'build_config_change', input: 'verdict' },
  { rule_id: 'policy_change', reason_code: 'policy_change', input: 'verdict' },
  { rule_id: 'data_change', reason_code: 'data_change', input: 'verdict' },
  { rule_id: 'business_region_changed', reason_code: 'business_region_changed', input: 'verdict' },
] as const;

export type Rule = (typeof RULES)[number];
export type RuleId = Rule['rule_id'];
export type ReasonCode = Rule['reason_code'];

const reasonByRule = new Map<RuleId, ReasonCode>(
  RULES.map((rule) => [rule.rule_id, rule.reason_code]),
);

export function reasonFor(rule: RuleId): ReasonCode {
  const reason = reasonByRule.get(rule);
  if (reason === undefined) {
    throw new Error('unknown rule id');
  }
  return reason;
}
