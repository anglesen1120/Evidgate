import { describe, expect, it } from 'vitest';

import type { RuleId } from './rules.js';
import {
  ROLE_PATTERN,
  UNBOUND_REASONS,
  cssRefusal,
  isUnboundStepMessage,
  locatorRefusal,
  unboundStepMessage,
  type ScriptLocator,
} from './scriptText.js';

describe('cssRefusal', () => {
  it.each([
    ['', 'locator_preference_order'],
    [' ', 'locator_preference_order'],
    ['#save ', 'locator_preference_order'],
    [' #save', 'locator_preference_order'],
    ['#save\n', 'locator_preference_order'],
    ['nth=0', 'locator_nth'],
    ['div nth=1', 'locator_nth'],
    ['*nth=2', 'locator_nth'],
    ['div > *nth = 2', 'locator_nth'],
    ['NTH=0', 'locator_nth'],
    ['a >> b', 'locator_chain'],
    ['a>>b', 'locator_chain'],
    ['/html', 'locator_xpath'],
    ['/a', 'locator_xpath'],
    ['..', 'locator_xpath'],
    ['../a', 'locator_xpath'],
    ['//a', 'locator_xpath'],
    ['a // b', 'locator_xpath'],
    ['(//a)[1]', 'locator_xpath'],
    ['xpath=//a', 'locator_xpath'],
    ['XPath=//a', 'locator_xpath'],
    ['xpath=a', 'locator_xpath'],
    ['XPath = a', 'locator_xpath'],
    ['a > xpath=b', 'locator_xpath'],
    ['css=button', 'locator_engine'],
    ['text=Save', 'locator_engine'],
    ['role=button', 'locator_engine'],
    ['id=save', 'locator_engine'],
    ['data-testid=save', 'locator_engine'],
    ['internal:role=button', 'locator_engine'],
    ['internal:has-text="x"', 'locator_engine'],
    ['a text=Save', 'locator_engine'],
    ['foo=bar', 'locator_engine'],
    ['span=Save', 'locator_engine'],
    ['"Save"', 'locator_engine'],
    ["'Save'", 'locator_engine'],
    [':nth-child(2)', 'locator_positional_css'],
    ['li:first-child', 'locator_positional_css'],
    ['li:last-child', 'locator_positional_css'],
    ['li:eq(0)', 'locator_positional_css'],
    ['li:lt(1)', 'locator_positional_css'],
    ['li:gt(1)', 'locator_positional_css'],
    [':right-of(div)', 'locator_positional_css'],
    [':left-of(div)', 'locator_positional_css'],
    [':above(div)', 'locator_positional_css'],
    [':below(div)', 'locator_positional_css'],
    [':near(div)', 'locator_positional_css'],
    ['li:NTH-CHILD(2)', 'locator_positional_css'],
    ['#a\\:b', 'locator_positional_css'],
    ['a/*x*/b', 'locator_positional_css'],
    ['a/*:first-child*/b', 'locator_positional_css'],
    ['li + li', 'locator_positional_css'],
    ['h2~p', 'locator_positional_css'],
    ['ul:has(+ div)', 'locator_positional_css'],
    ['[data-x="a"] + li', 'locator_positional_css'],
    ['[a="]"] + [b="]"]', 'locator_positional_css'],
    ['#a:-webkit-any(li,[) + li', 'locator_positional_css'],
    ['#a:-webkit-any(li,[) + li[id]', 'locator_positional_css'],
    ['a[href', 'locator_positional_css'],
    ['a:has-text("x)', 'locator_positional_css'],
  ])('cssRefusal(%j) is %s', (selector, rule) => {
    expect(cssRefusal(selector)).toBe(rule);
  });

  it.each([
    '#save',
    '.a .b',
    'button[data-kind="x"]',
    'ul > li.item',
    '#a.b',
    'div span',
    'a[href]',
    'a:hover',
    'a:focus',
    'a:not(.b)',
    'a:is(.b)',
    'a:has(.b)',
    'input:checked',
    'a[title="x=y"]',
    'a[title="xpath=1"]',
    '[data-x="xpath=1"]',
    '[data-nth="1"]',
    'input[type="text"]',
    '[class~="primary"]',
    '[data-x="a+b"]',
    '[data-x="a]+b"]',
    'a:has-text("C++ ~ guide")',
  ])('cssRefusal(%j) accepts it', (selector) => {
    expect(cssRefusal(selector)).toBeUndefined();
  });

  it('checks the nth engine before the chain marker', () => {
    expect(cssRefusal('div >> nth=1')).toBe('locator_nth');
  });
});

describe('locatorRefusal', () => {
  const accepted: readonly ScriptLocator[] = [
    { strategy: 'role', value: 'button', name: 'Save' },
    { strategy: 'label', value: 'Save' },
    { strategy: 'testid', value: 'save' },
    { strategy: 'text', value: 'Save' },
    { strategy: 'css', value: '#save' },
    { strategy: 'css', value: '.a .b' },
    { strategy: 'css', value: 'button[data-kind="x"]' },
    { strategy: 'css', value: 'ul > li.item' },
    { strategy: 'text', value: '//a' },
  ];

  it.each(accepted)('accepts %j', (locator) => {
    expect(locatorRefusal(locator)).toBeUndefined();
  });

  const refused: readonly (readonly [ScriptLocator, RuleId])[] = [
    [{ strategy: 'role', value: 'Button', name: 'Save' }, 'locator_preference_order'],
    [{ strategy: 'role', value: 'button2', name: 'Save' }, 'locator_preference_order'],
    [{ strategy: 'role', value: '', name: 'Save' }, 'locator_preference_order'],
    [{ strategy: 'role', value: 'button', name: '' }, 'locator_preference_order'],
    [{ strategy: 'label', value: '' }, 'locator_preference_order'],
    [{ strategy: 'testid', value: '' }, 'locator_preference_order'],
    [{ strategy: 'text', value: '' }, 'locator_preference_order'],
    [{ strategy: 'css', value: '' }, 'locator_preference_order'],
    [{ strategy: 'css', value: ' //a' }, 'locator_preference_order'],
    [{ strategy: 'css', value: 'li:first-child' }, 'locator_positional_css'],
    [{ strategy: 'css', value: 'a \\:b' }, 'locator_positional_css'],
    [{ strategy: 'css', value: 'a >> b' }, 'locator_chain'],
    [{ strategy: 'css', value: 'css=button' }, 'locator_engine'],
    [{ strategy: 'css', value: 'nth=0' }, 'locator_nth'],
    [{ strategy: 'css', value: '//a' }, 'locator_xpath'],
  ];

  it.each(refused)('refuses %j as %s', (locator, rule) => {
    expect(locatorRefusal(locator)).toBe(rule);
  });
});

describe('ROLE_PATTERN', () => {
  it.each(['button', 'link', 'checkbox'])('matches lower-case role %s', (role) => {
    expect(ROLE_PATTERN.test(role)).toBe(true);
  });

  it.each(['Button', 'BUTTON', 'button2', '', 'but ton', 'but-ton', 'button\n'])(
    'does not match %j',
    (role) => {
      expect(ROLE_PATTERN.test(role)).toBe(false);
    },
  );
});

describe('unbound step messages', () => {
  it('lists at least one reason', () => {
    expect(UNBOUND_REASONS.length).toBeGreaterThan(1);
  });

  it.each(
    UNBOUND_REASONS.flatMap((reason) => [1, 9, 10, 123456789].map((step) => ({ reason, step }))),
  )('round-trips step $step with reason $reason', ({ reason, step }) => {
    const message = unboundStepMessage(step, reason);
    expect(message).toBe(`evidgate: step ${step} is unbound (${reason})`);
    expect(isUnboundStepMessage(message)).toBe(true);
  });

  it.each([
    ['step 0', 'evidgate: step 0 is unbound (no_candidate)'],
    ['negative step', 'evidgate: step -1 is unbound (no_candidate)'],
    ['leading zero', 'evidgate: step 01 is unbound (no_candidate)'],
    ['decimal step', 'evidgate: step 1.0 is unbound (no_candidate)'],
    ['ten-digit step', 'evidgate: step 1000000000 is unbound (no_candidate)'],
    ['unknown reason', 'evidgate: step 1 is unbound (unknown)'],
    ['extra suffix on reason', 'evidgate: step 1 is unbound (no_candidatex)'],
    ['missing closing paren', 'evidgate: step 1 is unbound (no_candidate'],
    ['missing parens', 'evidgate: step 1 is unbound no_candidate'],
    ['trailing newline', 'evidgate: step 1 is unbound (no_candidate)\n'],
    ['leading space', ' evidgate: step 1 is unbound (no_candidate)'],
    ['trailing space', 'evidgate: step 1 is unbound (no_candidate) '],
    ['double space', 'evidgate: step  1 is unbound (no_candidate)'],
    ['upper-case prefix', 'Evidgate: step 1 is unbound (no_candidate)'],
    ['upper-case verdict', 'evidgate: step 1 is UNBOUND (no_candidate)'],
    ['trailing text', 'evidgate: step 1 is unbound (no_candidate) extra'],
    ['empty text', ''],
  ])('refuses %s', (_label, message) => {
    expect(isUnboundStepMessage(message)).toBe(false);
  });
});
