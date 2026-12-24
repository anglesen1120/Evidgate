// Locator rules over call syntax. The lint sees text only, so these judge the KIND of locator a
// script writes and the selector strings it refuses; whether a better locator existed on the
// page is a question for binding, which has the page. Callee names go through `calledName`, so
// bracket access and escaped identifiers are read the way the engine would run them.
import ts from 'typescript';

import { calledName, literalText, propertyKey } from '../ast.js';
import { ROLE_PATTERN, cssRefusal } from '../scriptText.js';

import type { RuleId } from '../rules.js';
import type { Detector } from '../types.js';

/** Calls whose first argument is a selector string, in every receiver. */
const SELECTOR_CALLEES: Readonly<Record<string, true>> = {
  locator: true,
  frameLocator: true,
  $: true,
  $$: true,
  waitForSelector: true,
};

/** Calls that pick by position instead of by what the element is. */
const POSITION_CALLEES: Readonly<Record<string, true>> = { nth: true, first: true, last: true };

/** Calls below the role and label strategies in the preference order; selector handles never rank. */
const LOWER_RANK_CALLEES: Readonly<Record<string, true>> = {
  getByPlaceholder: true,
  getByAltText: true,
  getByTitle: true,
  frameLocator: true,
  $: true,
  $$: true,
};

/** The rule `cssRefusal` raises for a selector literal passed to a selector call, if any. */
function selectorRefusal(node: ts.Node): RuleId | undefined {
  const name = calledName(node);
  if (name === undefined || SELECTOR_CALLEES[name] !== true || !ts.isCallExpression(node)) {
    return undefined;
  }
  const selector = literalText(node.arguments[0]);
  return selector === undefined ? undefined : cssRefusal(selector);
}

/**
 * Whether the options carry a usable `name`. The last `name` member wins, as at run time, and a
 * spread after it may overwrite it, so a name the lint cannot see counts as absent.
 */
function hasAccessibleName(options: ts.Expression | undefined): boolean {
  if (options === undefined || !ts.isObjectLiteralExpression(options)) return false;
  let named = false;
  for (const member of options.properties) {
    if (ts.isSpreadAssignment(member)) {
      named = false;
    } else if (ts.isShorthandPropertyAssignment(member)) {
      if (member.name.text === 'name') named = true;
    } else if (ts.isPropertyAssignment(member) && propertyKey(member.name) === 'name') {
      named = literalText(member.initializer) !== '';
    }
  }
  return named;
}

function isUnnamedRole(node: ts.Node): boolean {
  if (calledName(node) !== 'getByRole' || !ts.isCallExpression(node)) return false;
  const role = literalText(node.arguments[0]);
  if (role !== undefined && !ROLE_PATTERN.test(role)) return true;
  return !hasAccessibleName(node.arguments[1]);
}

const refusedAs =
  (rule: RuleId) =>
  (node: ts.Node): boolean =>
    selectorRefusal(node) === rule;

const MATCHERS: Readonly<Record<LocatorRuleId, (node: ts.Node) => boolean>> = {
  locator_preference_order: (node) => {
    const name = calledName(node);
    return (
      selectorRefusal(node) === 'locator_preference_order' ||
      (name !== undefined && LOWER_RANK_CALLEES[name] === true) ||
      isUnnamedRole(node)
    );
  },
  locator_xpath: refusedAs('locator_xpath'),
  locator_nth: (node) => {
    const name = calledName(node);
    return (
      selectorRefusal(node) === 'locator_nth' ||
      (name !== undefined && POSITION_CALLEES[name] === true)
    );
  },
  locator_positional_css: refusedAs('locator_positional_css'),
  locator_chain: refusedAs('locator_chain'),
  locator_engine: refusedAs('locator_engine'),
};

type LocatorRuleId = Extract<RuleId, `locator_${string}`>;

/** One detector per locator rule id, in the order the rules are published. */
export const LOCATOR_DETECTORS: readonly Detector[] = (
  [
    'locator_preference_order',
    'locator_xpath',
    'locator_nth',
    'locator_positional_css',
    'locator_chain',
    'locator_engine',
  ] as const satisfies readonly LocatorRuleId[]
).map((name) => ({ name, matches: MATCHERS[name] }));
