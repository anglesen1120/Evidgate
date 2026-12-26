// The one verdict over a patch: both scripts are linted, compared, and accepted only when the
// patched text is the baseline with locator calls of one step printed anew. Unknown is refused.
import { withinBudget } from './budget.js';
import { compareParsed } from './compare.js';
import { diffScripts, onlyLocatorsRewritten, type ScriptDiff } from './diff.js';
import { footprintOf } from './footprint.js';
import { inspectScript, type Inspected } from './lint.js';
import { locatorRulesFired } from './locatorChange.js';
import { resetParser } from './parse.js';
import { MAX_FINDINGS, REASON_SPEC_VERSION, reasonFor, type RuleId } from './rules.js';
import { readScriptModel } from './scriptModel.js';
import { contentHashOf } from './scriptText.js';

import type ts from 'typescript';
import type { AstChange, Finding, PatchCheck, PatchVerdict, ScriptSide } from './types.js';

/** Shorter than the lint's own budget, so a process that judges one patch ends inside 30 s. */
export const VERDICT_BUDGET_MS = 25_000;

/** Which pair rule gives the reason when several fire. Script findings come before all of them. */
const PAIR_PRIORITY: readonly RuleId[] = [
  'assertion_removed',
  'testid_change',
  'build_config_change',
  'policy_change',
  'data_change',
  'business_region_changed',
  'assertion_weakened',
  'patch_scope',
  'patch_empty',
];

/** The rules that read one statement against its baseline counterpart. */
const STATEMENT_RULES = [
  'testid_change',
  'business_region_changed',
  'assertion_weakened',
  'data_change',
] as const;

/** Each evaluated pair rule and whether it fired. */
type PairRules = Map<RuleId, boolean>;

interface Judged {
  readonly rules: PairRules;
  readonly changes: readonly AstChange[];
}

function record(rules: PairRules, rule: RuleId, fired: boolean): void {
  rules.set(rule, fired || rules.get(rule) === true);
}

/** The checks that need only two parsed trees, so they answer for a script the lint refused. */
function parsedPair(baseline: ts.SourceFile, patched: ts.SourceFile, rules: PairRules): void {
  for (const check of compareParsed(baseline, patched).checks) {
    record(rules, check.name, check.verdict === 'reject');
  }
  const before = footprintOf(baseline);
  const after = footprintOf(patched);
  const moved = (left: readonly string[], right: readonly string[]): boolean =>
    JSON.stringify(left) !== JSON.stringify(right);
  record(rules, 'build_config_change', moved(before.buildConfig, after.buildConfig));
  record(rules, 'policy_change', moved(before.policy, after.policy));
}

function acceptedPair(
  baseline: ts.SourceFile,
  patched: ts.SourceFile,
  knownTestIds: readonly string[],
  rules: PairRules,
): readonly AstChange[] {
  const diff: ScriptDiff = diffScripts(readScriptModel(baseline), readScriptModel(patched));
  const fired = new Set<RuleId>(locatorRulesFired(diff.locators, knownTestIds));
  if (diff.dataChanged) fired.add('data_change');
  for (const rule of STATEMENT_RULES) {
    // A rule that found nothing did not pass when some statements were never compared, and
    // neither did the pass the tree check recorded for it.
    if (diff.complete || fired.has(rule)) record(rules, rule, fired.has(rule));
    else if (rules.get(rule) === false) rules.delete(rule);
  }

  const changes = [...diff.changes];
  const onlyLocators = changes.length === diff.locators.length;
  if (onlyLocators && !onlyLocatorsRewritten(baseline.text, patched.text, diff.locators)) {
    changes.push({ kind: 'text' });
  }
  const steps = new Set(changes.map((change) => change.step));
  record(rules, 'patch_empty', changes.length === 0);
  // Past the cap the summary would drop entries a caller must act on, so such a patch is refused.
  const beyond = changes.length > diff.locators.length || changes.length > MAX_FINDINGS;
  record(rules, 'patch_scope', beyond || steps.size > 1);
  return changes.slice(0, MAX_FINDINGS);
}

function judgePair(
  baseline: Inspected,
  patched: Inspected,
  knownTestIds: readonly string[],
): Judged {
  const rules: PairRules = new Map();
  if (baseline.source === undefined || patched.source === undefined) {
    return { rules, changes: [] };
  }
  parsedPair(baseline.source, patched.source, rules);
  if (baseline.result.verdict !== 'accept') return { rules, changes: [] };
  if (patched.result.verdict === 'accept') {
    const changes = acceptedPair(baseline.source, patched.source, knownTestIds, rules);
    return { rules, changes };
  }
  // A shape outside the grammar is, against an accepted baseline, a change beyond a locator.
  if (patched.result.findings.every((finding) => finding.rule_id === 'closed_grammar')) {
    record(rules, 'patch_scope', true);
  }
  return { rules, changes: [] };
}

/** A script that could not be parsed reports only the rule that refused it. */
function sideChecks(side: ScriptSide, inspected: Inspected): PatchCheck[] {
  const { checks } = inspected.result;
  const evaluated =
    inspected.source === undefined ? checks.filter((check) => check.verdict === 'reject') : checks;
  return evaluated.map((check) => ({ ...check, source: side }));
}

function pairChecks(rules: PairRules): PatchCheck[] {
  return [...rules].map(([name, fired]) =>
    fired ? { name, verdict: 'reject', reason_code: reasonFor(name) } : { name, verdict: 'accept' },
  );
}

function isInputFinding(finding: Finding): boolean {
  return finding.rule_id === 'input_size' || finding.rule_id === 'input_syntax';
}

function refusingRule(
  baseline: Inspected,
  patched: Inspected,
  rules: PairRules,
): RuleId | undefined {
  const before = baseline.result.findings;
  const after = patched.result.findings;
  const finding =
    before.find(isInputFinding) ??
    after.find(isInputFinding) ??
    before[0] ??
    after.find((found) => found.rule_id !== 'closed_grammar');
  return finding?.rule_id ?? PAIR_PRIORITY.find((rule) => rules.get(rule) === true);
}

/** The verdict for input that could not be judged at all. */
export function refusedVerdict(rule: RuleId): PatchVerdict {
  return {
    verdict: 'reject',
    reason_code: reasonFor(rule),
    reason_spec_version: REASON_SPEC_VERSION,
    checks: [{ name: rule, verdict: 'reject', reason_code: reasonFor(rule) }],
    ast_diff_summary: [],
    patched_content_hash: null,
  };
}

/** Judges a patched text against an already inspected baseline; the caller sets the budget. */
export function judgePatch(
  baseline: Inspected,
  patchedText: string,
  knownTestIds: readonly string[],
): PatchVerdict {
  const patched = inspectScript(patchedText);
  const { rules, changes } = judgePair(baseline, patched, knownTestIds);
  const rule = refusingRule(baseline, patched, rules);
  return {
    verdict: rule === undefined ? 'accept' : 'reject',
    ...(rule === undefined ? {} : { reason_code: reasonFor(rule) }),
    reason_spec_version: REASON_SPEC_VERSION,
    checks: [
      ...sideChecks('baseline', baseline),
      ...sideChecks('patched', patched),
      ...pairChecks(rules),
    ],
    ast_diff_summary: changes,
    patched_content_hash: rule === undefined ? contentHashOf(patchedText) : null,
  };
}

/** Whether `patchedSource` may replace `baselineSource`. Never throws. */
export function validatePatch(
  baselineSource: string,
  patchedSource: string,
  options: { readonly knownTestIds?: readonly string[] } = {},
): PatchVerdict {
  const knownTestIds = options.knownTestIds ?? [];
  try {
    return withinBudget(
      () => judgePatch(inspectScript(baselineSource), patchedSource, knownTestIds),
      VERDICT_BUDGET_MS,
    );
  } catch {
    resetParser();
    return refusedVerdict('input_syntax');
  }
}
