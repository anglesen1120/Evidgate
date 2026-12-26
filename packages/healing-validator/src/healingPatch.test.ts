import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { readHealingPatch } from './healingPatch.js';

interface FixtureCase {
  readonly name: string;
  readonly patch: unknown;
}

function cases(file: string): readonly FixtureCase[] {
  const url = new URL(`../../../contracts/healing/fixtures/${file}`, import.meta.url);
  const document = JSON.parse(readFileSync(url, 'utf8')) as { cases: FixtureCase[] };
  return document.cases;
}

const roleLocator = { strategy: 'role', role: 'button', name: 'Save order', exact: true };
const testidLocator = { strategy: 'testid', value: 'save', exact: false };
const patch = {
  schema_version: 1,
  base_script_revision: '0198a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b',
  base_content_hash: `sha256:${'1a'.repeat(32)}`,
  step_no: 1,
  old_locator: roleLocator,
  new_locator: testidLocator,
};

describe('readHealingPatch', () => {
  const golden = cases('healing-patch.golden.json');
  const refused = cases('healing-patch.refused.json');

  it('has golden and refused cases to judge', () => {
    expect(golden.length).toBeGreaterThan(0);
    expect(refused.length).toBeGreaterThan(0);
  });

  it.each(golden)('reads the golden case $name unchanged', (entry) => {
    expect(readHealingPatch(entry.patch)).toStrictEqual(entry.patch);
  });

  it.each(refused)('refuses the case $name', (entry) => {
    expect(readHealingPatch(entry.patch)).toBeUndefined();
  });

  it.each([
    ['a later schema version', { ...patch, schema_version: 2 }],
    ['a text schema version', { ...patch, schema_version: '1' }],
    ['step 201', { ...patch, step_no: 201 }],
    ['a fractional step', { ...patch, step_no: 1.5 }],
    ['a text step', { ...patch, step_no: '1' }],
    ['an upper-case revision', { ...patch, base_script_revision: 'A'.repeat(36) }],
    ['a short hash', { ...patch, base_content_hash: 'sha256:1a' }],
    ['an unknown locator member', { ...patch, new_locator: { ...testidLocator, nth: 0 } }],
    ['a text exact', { ...patch, new_locator: { ...testidLocator, exact: 'false' } }],
    ['an empty value', { ...patch, new_locator: { ...testidLocator, value: '' } }],
    ['201 code points', { ...patch, new_locator: { ...testidLocator, value: 'é'.repeat(201) } }],
    ['an upper-case role', { ...patch, old_locator: { ...roleLocator, role: 'Button' } }],
    ['a 41-letter role', { ...patch, old_locator: { ...roleLocator, role: 'a'.repeat(41) } }],
    ['a lone surrogate in a name', { ...patch, old_locator: { ...roleLocator, name: '\ud800' } }],
    [
      'a lone surrogate in a value',
      { ...patch, new_locator: { ...testidLocator, value: '\udc00' } },
    ],
    ['a lone surrogate in the revision', { ...patch, base_script_revision: '\ud800' }],
    ['inherited members', Object.create(patch)],
    ['an own __proto__ member', { ...patch, ...JSON.parse('{"__proto__":{}}') }],
    ['an accessor', Object.defineProperty({ ...patch }, 'step_no', { get: () => 1 })],
    ['a symbol member', { ...patch, [Symbol('extra')]: true }],
    ['an array', [patch]],
    ['null', null],
    ['text', JSON.stringify(patch)],
  ])('refuses %s', (_, value) => {
    expect(readHealingPatch(value)).toBeUndefined();
  });

  it('counts the text bound in code points', () => {
    const value = '😀'.repeat(200);
    const read = readHealingPatch({ ...patch, new_locator: { ...testidLocator, value } });
    expect(read?.new_locator.value).toBe(value);
  });
});
