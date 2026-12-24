import { describe, expect, it } from 'vitest';

import { allNodes } from '../ast.js';
import { parseScript } from '../parse.js';
import { RULES } from '../rules.js';

import { LOCATOR_DETECTORS } from './locator.js';

function firedRules(script: string): string[] {
  const parsed = parseScript(script);
  if (!parsed.ok) throw new Error(`fixture did not parse: ${parsed.rule}`);
  const nodes = allNodes(parsed.source);
  return LOCATOR_DETECTORS.filter((detector) => nodes.some((node) => detector.matches(node))).map(
    (detector) => detector.name,
  );
}

function itRefuses(rule: string, scripts: readonly string[]): void {
  it.each(scripts)(`reports ${rule} for %s`, (script) => {
    expect(firedRules(script)).toContain(rule);
  });
}

function itAccepts(scripts: readonly string[]): void {
  it.each(scripts)('reports no locator rule (positive control for every rule) for %s', (script) => {
    expect(firedRules(script)).toEqual([]);
  });
}

describe('LOCATOR_DETECTORS', () => {
  it('names each locator rule id exactly once, in the rules order', () => {
    const expected = RULES.map((rule) => rule.rule_id).filter((id) => id.startsWith('locator_'));
    expect(expected.length).toBe(6);
    expect(LOCATOR_DETECTORS.map((detector) => detector.name)).toEqual(expected);
  });

  itAccepts([
    "page.locator('#save');",
    "page.locator('.a .b');",
    'page.locator(\'button[data-kind="x"]\');',
    "page.locator('ul > li.item');",
    "page.waitForSelector('#save');",
    "page.locator('#a').filter({ hasText: 'Save' });",
    "page.getByLabel('Save');",
    "page.getByTestId('save');",
    "page.getByText('Save');",
    "page.getByRole('button', { name: 'Save' });",
    "page.getByRole('button', { name: 'Save', disabled: true });",
    "page.getByRole('button', { 'name': 'Save' });",
    "page.getByRole('button', { ['name']: 'Save' });",
    "const name = 'Save'; page.getByRole('button', { name });",
    "page.getByRole('button', { name: label });",
    "page.getByRole(roleName, { name: 'Save' });",
    'const selector = "//a"; // text only',
  ]);

  describe('locator_preference_order', () => {
    itRefuses('locator_preference_order', [
      "page.locator('');",
      "page.locator(' #save');",
      "page.locator('#save ');",
      "page.getByPlaceholder('Search');",
      "page.getByAltText('Logo');",
      "page.getByTitle('Title');",
      "page.frameLocator('#frame');",
      "page.$('#save');",
      "page.$$('#save');",
      "page['getByPlaceholder']('Search');",
      'page.\\u0066rameLocator("#frame");',
      "page.getByRole('button');",
      "page.getByRole('button', {});",
      "page.getByRole('button', { disabled: true });",
      "page.getByRole('button', { name: '' });",
      "page.getByRole('button', { ...extra });",
      "page.getByRole('button', { name: 'Save', ...extra });",
      'page.getByRole("button", options);',
      "page.getByRole('BUTTON', { name: 'Save' });",
    ]);
  });

  describe('locator_xpath', () => {
    itRefuses('locator_xpath', [
      "page.locator('//button');",
      "page.locator('xpath=//button');",
      "page.locator('XPath=//button');",
      "page.locator('xpath=button');",
      'page.locator(\'//a[@href="x"]\');',
      "page.locator('(//a)[1]');",
      "page.locator('..');",
      "page.locator('../a');",
      "page.locator('/html');",
      "page.waitForSelector('//a');",
      "page['locator']('//a');",
      'page.\\u006cocator("//a");',
      'page.locator(`//a`);',
    ]);
  });

  describe('locator_nth', () => {
    itRefuses('locator_nth', [
      "page.locator('#a').nth(0);",
      "page.locator('#a').first();",
      "page.locator('#a').last();",
      "page.locator('#a')['nth'](1);",
      "page.locator('#a').\\u006eth(0);",
      "page.locator('nth=0');",
      "page.locator('div *nth=2');",
    ]);
  });

  describe('locator_positional_css', () => {
    itRefuses('locator_positional_css', [
      "page.locator('button:nth-child(2)');",
      "page.locator('li:first-child');",
      "page.locator('li:eq(0)');",
      "page.locator('a\\\\:b');",
      "page.locator('a/*:first-child*/b');",
      "page['locator']('li:last-child');",
      "page.waitForSelector('li:NTH-CHILD(1)');",
    ]);
  });

  describe('locator_chain', () => {
    itRefuses('locator_chain', [
      "page.locator('button >> text=Save');",
      "page.locator('button>>text=Save');",
      "page.waitForSelector('a >> b');",
      "page['locator']('a >> b');",
      'page.locator(`a >> b`);',
    ]);
  });

  describe('locator_engine', () => {
    itRefuses('locator_engine', [
      "page.locator('css=button');",
      "page.locator('text=Save');",
      "page.locator('role=button');",
      "page.locator('id=save');",
      "page.locator('data-testid=save');",
      "page.locator('internal:role=button');",
      'page.locator(\'internal:has-text="x"\');',
      "page.locator('span=Save');",
      'page.locator(\'"Save"\');',
      "page.waitForSelector('foo=bar');",
    ]);
  });
});
