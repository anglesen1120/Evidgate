// The rules over one replaced locator: what it may stop naming, and what an assertion's new
// subject means for the check it makes.
import { MATCHERS } from './grammar.js';
import { changesName, isKnownTestId } from './nameRule.js';

import type { RuleId } from './rules.js';
import type { LocatorSite } from './scriptModel.js';
import type { ScriptLocator } from './scriptText.js';

/**
 * What a matcher claims about its subject. `presence` needs the element to be there, so a wrong
 * subject tends to fail; `absence` passes for a subject that matches nothing.
 */
export type MatcherClass = 'presence' | 'absence' | 'no_locator';

export const MATCHER_CLASSES: Readonly<Record<string, MatcherClass>> = {
  toBeVisible: 'presence',
  toHaveValue: 'presence',
  toBeHidden: 'absence',
  toHaveURL: 'no_locator',
};

export interface LocatorChange {
  /** The baseline call that was replaced. */
  readonly old: LocatorSite;
  readonly next: ScriptLocator;
  /** Set when the statement is an assertion that keeps its matcher. */
  readonly assertion?: MatcherClass;
}

export function isAssertionOp(op: string): boolean {
  return Object.hasOwn(MATCHERS, op);
}

/** A matcher nobody classified may pass on nothing, so it counts as `absence`. */
export function matcherClass(matcher: string): MatcherClass {
  const known = Object.hasOwn(MATCHER_CLASSES, matcher) ? MATCHER_CLASSES[matcher] : undefined;
  return known ?? 'absence';
}

export function locatorRulesFired(
  changes: readonly LocatorChange[],
  knownTestIds: readonly string[],
): ReadonlySet<RuleId> {
  const fired = new Set<RuleId>();
  for (const { old, next, assertion } of changes) {
    if (old.locator.strategy === 'testid' && !isKnownTestId(next, knownTestIds)) {
      fired.add('testid_change');
    }
    if (changesName(old.locator, next, knownTestIds)) fired.add('business_region_changed');
    if (assertion !== undefined && assertion !== 'presence') fired.add('assertion_weakened');
  }
  return fired;
}
