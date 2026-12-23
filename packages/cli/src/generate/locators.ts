// Locator policy (role -> label -> test id -> text -> css) as ordered candidate groups and
// the one place that turns a Locator into the Playwright object actually queried. Counts are
// always taken on that emitted object with exact matching, never on a looser variant.
import type { Locator as PlaywrightLocator, Page } from '@playwright/test';

import type { Action } from './stepRules.js';
import { ELEMENT_ROLES, type Target } from './stepTokens.js';
import type { Locator, StepReason } from './types.js';

/** Roles a bare name may match when the step gave no element word. */
export const ROLE_FIT: Readonly<Record<Action['kind'], readonly string[]>> = {
  goto: [],
  click: ['button', 'link', 'menuitem', 'tab'],
  check: ['checkbox', 'radio', 'switch'],
  uncheck: ['checkbox', 'switch'],
  hover: ['button', 'link', 'menuitem', 'tab'],
  fill: ['textbox', 'searchbox', 'spinbutton'],
  select: ['combobox', 'listbox'],
};

export function rolesForAction(kind: Action['kind'], target: Target): readonly string[] {
  return target.kind !== null ? ELEMENT_ROLES[target.kind] : ROLE_FIT[kind];
}

export const CSS_ID = /^#[A-Za-z][A-Za-z0-9_-]{0,63}$/;
const MAX_VALUE = 200;

/** One strategy's locators: several roles share the role strategy, every other has one. */
export function candidateGroups(
  name: string,
  roles: readonly string[],
): readonly (readonly Locator[])[] {
  if (name.length === 0 || name.length > MAX_VALUE) return [];
  const groups: (readonly Locator[])[] = [];
  if (roles.length > 0) {
    groups.push(roles.map((role) => ({ strategy: 'role', value: role, name })));
  }
  groups.push([{ strategy: 'label', value: name }]);
  groups.push([{ strategy: 'testid', value: name }]);
  groups.push([{ strategy: 'text', value: name }]);
  if (CSS_ID.test(name)) groups.push([{ strategy: 'css', value: name }]);
  return groups;
}

/**
 * What an absence assertion is emitted (and probed) as: the role locators of the element kind
 * the step names; with no kind, the visible text plus, for an `#id` name that text can never
 * match, that selector.
 */
export function absenceTargets(name: string, roles: readonly string[]): readonly Locator[] {
  if (roles.length > 0) return roles.map((role) => ({ strategy: 'role', value: role, name }));
  const text: Locator = { strategy: 'text', value: name };
  return CSS_ID.test(name) ? [text, { strategy: 'css', value: name }] : [text];
}

export function toPlaywrightLocator(page: Page, locator: Locator): PlaywrightLocator {
  switch (locator.strategy) {
    case 'role':
      return page.getByRole(locator.value as Parameters<Page['getByRole']>[0], {
        name: locator.name,
        exact: true,
      });
    case 'label':
      return page.getByLabel(locator.value, { exact: true });
    case 'testid':
      return page.getByTestId(locator.value);
    case 'text':
      return page.getByText(locator.value, { exact: true });
    case 'css':
      return page.locator(locator.value);
  }
}

function hiddenPlaywrightLocator(page: Page, locator: Locator): PlaywrightLocator {
  if (locator.strategy === 'role') {
    return page.getByRole(locator.value as Parameters<Page['getByRole']>[0], {
      name: locator.name,
      exact: true,
      includeHidden: true,
    });
  }
  return toPlaywrightLocator(page, locator).filter({ visible: false });
}

export interface MatchCounts {
  /** Matches of exactly the locator that would be emitted. */
  readonly exact: number;
  /** Of those, the ones currently shown on the page. */
  readonly visible: number;
  /** Matches that exist in the DOM/accessibility tree but are hidden. */
  readonly hidden: number;
}

export async function countMatches(page: Page, locator: Locator): Promise<MatchCounts> {
  const emitted = toPlaywrightLocator(page, locator);
  const exact = await emitted.count();
  const hidden = await hiddenPlaywrightLocator(page, locator).count();
  const visible = locator.strategy === 'role' ? exact : Math.max(0, exact - hidden);
  return { exact, visible, hidden };
}

export type Resolution =
  | { readonly kind: 'found'; readonly locator: Locator; readonly handle: PlaywrightLocator }
  | { readonly kind: 'unbound'; readonly reason: StepReason };

/**
 * First strategy with any match decides. More than one match (across the roles of one
 * strategy too) is ambiguous; hidden-only is a failed pre-check; no match anywhere is
 * `no_candidate`.
 */
export async function resolveTarget(
  page: Page,
  groups: readonly (readonly Locator[])[],
): Promise<Resolution> {
  for (const group of groups) {
    let exact = 0;
    let visible = 0;
    let hidden = 0;
    let visibleLocator: Locator | undefined;
    for (const locator of group) {
      const counts = await countMatches(page, locator);
      exact += counts.exact;
      visible += counts.visible;
      hidden += counts.hidden;
      if (counts.exact === 1 && counts.visible === 1) visibleLocator = locator;
    }
    if (exact > 1) return { kind: 'unbound', reason: 'ambiguous_match' };
    if (exact === 1 || hidden > 0) {
      // One emitted match that is hidden, or only hidden matches: the strategy did match.
      if (visible === 0) return { kind: 'unbound', reason: 'pre_check_failed' };
      if (visible !== 1 || visibleLocator === undefined)
        return { kind: 'unbound', reason: 'pre_check_failed' };
      return {
        kind: 'found',
        locator: visibleLocator,
        handle: toPlaywrightLocator(page, visibleLocator),
      };
    }
  }
  return { kind: 'unbound', reason: 'no_candidate' };
}
