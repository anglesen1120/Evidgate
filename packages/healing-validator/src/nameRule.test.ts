// The name rule against the contract's wording and against what the server's rules propose.
import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { changesName, keepsMeaning, MIN_SIMILARITY, NEUTRAL_WORDS } from './nameRule.js';

import type { ScriptLocator } from './scriptText.js';

interface FixtureLocator {
  readonly strategy: 'role' | 'label' | 'testid' | 'text' | 'css';
  readonly role?: string;
  readonly name?: string;
  readonly value?: string;
}

function read(path: string): unknown {
  return JSON.parse(readFileSync(new URL(`../../../${path}`, import.meta.url), 'utf8'));
}

function scriptLocator(from: FixtureLocator): ScriptLocator {
  return from.strategy === 'role'
    ? { strategy: 'role', value: from.role ?? '', name: from.name ?? '' }
    : { strategy: from.strategy, value: from.value ?? '' };
}

describe('name rule', () => {
  it('WordsAndFloor_ComparedWithTheContract_AreTheSame', () => {
    const contract = read('contracts/healing/validation-reasons.json') as {
      name_rule: { neutral_words: string[]; min_similarity: number };
    };
    expect(NEUTRAL_WORDS).toEqual(contract.name_rule.neutral_words);
    expect(MIN_SIMILARITY).toBe(contract.name_rule.min_similarity);
  });

  it.each([
    ['Check', 'Checkout', true],
    ['Log', 'Logout', true],
    ['Sign', 'Signout', true],
    ['Order', 'Orders', false],
    ['Save order', 'Save the order', false],
  ])('%s_To_%s_ChangesTheNameIs%s', (old, name, expected) => {
    const button = (label: string): ScriptLocator => ({
      strategy: 'role',
      value: 'button',
      name: label,
    });
    expect(changesName(button(old), button(name), [])).toBe(expected);
  });

  it('EveryProposalOfTheServerRules_Judged_KeepsTheName', () => {
    const fixture = read('fixtures/locator-rules/v1.json') as {
      cases: {
        name: string;
        old: FixtureLocator;
        earlier_test_ids: string[];
        proposals: FixtureLocator[];
      }[];
    };
    const refused = fixture.cases.flatMap(({ name, old, earlier_test_ids, proposals }) =>
      proposals
        .filter((next) => changesName(scriptLocator(old), scriptLocator(next), earlier_test_ids))
        .map(() => name),
    );
    expect(refused).toEqual([]);
    expect(fixture.cases.flatMap((entry) => entry.proposals).length).toBeGreaterThan(10);
  });

  it.each([
    ['Save order', 'Save the order', true],
    ['Save order', 'Save orders:', true],
    ['Order history', 'Our order history', true],
    ['Save order', 'SAVE ORDER', true],
    ['Save order', 'Save order and pay', false],
    ['Save order', 'Unsave order', false],
    ['Save order', 'Save order 2', false],
    ['Save order', 'Save order $', false],
    ['Copy invoice', 'Copy invoice link', false],
    ['Delete a customer account', 'Delete all customer account', false],
    ['Pay 10', 'Pay 100', false],
    ['Save order', 'Save', false],
    ['Save\u0085order', 'Save order', true],
    ['  ', 'Pay', false],
  ])('%s_To_%s_KeepsMeaningIs%s', (old, name, expected) => {
    expect(keepsMeaning(old, name)).toBe(expected);
  });
});
