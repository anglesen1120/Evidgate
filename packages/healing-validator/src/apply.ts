// The one function that writes a healing patch into a script. It replaces the characters of one
// locator call and copies every other byte, so a change outside that call cannot come from here.
import { withinBudget } from './budget.js';
import { inspectScript, type Inspected } from './lint.js';
import { resetParser } from './parse.js';
import { reasonFor, type ReasonCode, type RuleId } from './rules.js';
import { readScriptModel } from './scriptModel.js';
import {
  contentHashOf,
  locatorExpression,
  locatorRefusal,
  printsExact,
  type ScriptLocator,
} from './scriptText.js';

import type { HealingPatch, PatchLocatorDocument } from './healingPatch.js';

type Applied =
  { readonly ok: true; readonly patched: string } | { readonly ok: false; readonly rule: RuleId };

export type ApplyResult =
  | { readonly ok: true; readonly patched: string }
  | { readonly ok: false; readonly rule_id: RuleId; readonly reason_code: ReasonCode };

/** The locator a document names, or `undefined` when no printed call can be it. */
function printable(document: PatchLocatorDocument): ScriptLocator | undefined {
  const { strategy, exact, role, name, value } = document;
  if (exact !== printsExact(strategy)) return undefined;
  if (strategy === 'role') {
    return role === undefined || name === undefined ? undefined : { strategy, value: role, name };
  }
  return value === undefined ? undefined : { strategy, value };
}

function sameLocator(left: ScriptLocator, right: ScriptLocator): boolean {
  if (left.strategy !== right.strategy || left.value !== right.value) return false;
  return left.strategy !== 'role' || (right.strategy === 'role' && left.name === right.name);
}

function refused(rule: RuleId): Applied {
  return { ok: false, rule };
}

/** Applies a patch to an already inspected baseline; the caller sets the time budget. */
export function applyTo(baselineText: string, baseline: Inspected, patch: HealingPatch): Applied {
  const { source, result } = baseline;
  if (source === undefined || result.verdict !== 'accept') {
    return refused(result.findings[0]?.rule_id ?? 'input_syntax');
  }
  if (patch.base_content_hash !== contentHashOf(baselineText)) {
    return refused('base_content_mismatch');
  }
  const step = readScriptModel(source).steps[patch.step_no - 1];
  if (step === undefined) return refused('step_not_found');
  const sites = step.statements.flatMap(({ target }) => (target === undefined ? [] : [target]));
  if (sites.length === 0) return refused('step_without_locator');

  const old = printable(patch.old_locator);
  if (old === undefined) return refused('old_locator_mismatch');
  const [site, another] = sites.filter((candidate) => sameLocator(candidate.locator, old));
  if (site === undefined) return refused('old_locator_mismatch');
  if (another !== undefined) return refused('old_locator_ambiguous');

  const next = printable(patch.new_locator);
  if (next === undefined) return refused('input_syntax');
  if (sameLocator(old, next)) return refused('patch_empty');
  const rule = locatorRefusal(next);
  if (rule !== undefined) return refused(rule);
  return {
    ok: true,
    patched:
      baselineText.slice(0, site.start) + locatorExpression(next) + baselineText.slice(site.end),
  };
}

function published(applied: Applied): ApplyResult {
  return applied.ok
    ? applied
    : { ok: false, rule_id: applied.rule, reason_code: reasonFor(applied.rule) };
}

/** The script with the patch's one locator replaced, or why not. Never throws. */
export function applyHealingPatch(baselineSource: string, patch: HealingPatch): ApplyResult {
  try {
    return published(
      withinBudget(() => applyTo(baselineSource, inspectScript(baselineSource), patch)),
    );
  } catch {
    resetParser();
    return published(refused('input_syntax'));
  }
}
