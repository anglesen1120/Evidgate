import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { applyHealingPatch } from './apply.js';
import { inStep, script, step } from './grammar.testing.js';
import { inspectScript, lintScript } from './lint.js';
import { readScriptModel } from './scriptModel.js';
import { contentHashOf } from './scriptText.js';

import type { HealingPatch, PatchLocatorDocument } from './healingPatch.js';

const role = (name: string): PatchLocatorDocument => ({
  strategy: 'role',
  role: 'button',
  name,
  exact: true,
});
const label = (value: string): PatchLocatorDocument => ({ strategy: 'label', value, exact: true });
const text = (value: string): PatchLocatorDocument => ({ strategy: 'text', value, exact: true });
const testid = (value: string): PatchLocatorDocument => ({
  strategy: 'testid',
  value,
  exact: false,
});
const css = (value: string): PatchLocatorDocument => ({ strategy: 'css', value, exact: false });

const PAY = 'page.getByRole("button", { name: "Pay now", exact: true })';
const PAY_CLICK = `await ${PAY}.click();`;

const BASELINE = script([
  ...step([
    PAY_CLICK,
    'await page.getByLabel("Email", { exact: true }).fill("buyer@example.test");',
    'await page.getByTestId("consent").check();',
    'await page.getByText("Total", { exact: true }).click();',
    'await expect(page.locator("#done")).toBeVisible();',
  ]),
  ...step([PAY_CLICK]),
]);

function patchOf(
  oldLocator: PatchLocatorDocument,
  newLocator: PatchLocatorDocument,
  changes: { readonly baseline?: string; readonly step?: number } = {},
): HealingPatch {
  return {
    schema_version: 1,
    base_script_revision: '0198a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b',
    base_content_hash: contentHashOf(changes.baseline ?? BASELINE),
    step_no: changes.step ?? 1,
    old_locator: oldLocator,
    new_locator: newLocator,
  };
}

function patched(baseline: string, patch: HealingPatch): string {
  const applied = applyHealingPatch(baseline, patch);
  if (!applied.ok) throw new Error(`refused: ${applied.rule_id}`);
  return applied.patched;
}

/** The text with only its first occurrence of `from` changed. */
function replaced(baseline: string, from: string, to: string): string {
  const at = baseline.indexOf(from);
  if (at < 0) throw new Error(`fixture missing: ${from}`);
  return baseline.slice(0, at) + to + baseline.slice(at + from.length);
}

describe('applyHealingPatch', () => {
  it.each([
    ['role', role('Pay now'), role('Pay'), PAY],
    ['label', label('Email'), label('E-mail'), 'page.getByLabel("Email", { exact: true })'],
    ['testid', testid('consent'), testid('agree'), 'page.getByTestId("consent")'],
    ['text', text('Total'), text('Sum'), 'page.getByText("Total", { exact: true })'],
    ['css', css('#done'), css('#finished'), 'page.locator("#done")'],
  ])('replaces one %s locator and no other byte', (_, from, to, printed) => {
    const result = patched(BASELINE, patchOf(from, to));
    const next = printed.replace(from.name ?? from.value ?? '', to.name ?? to.value ?? '');
    expect(result).toBe(replaced(BASELINE, printed, next));
    expect(lintScript(result).verdict).toBe('accept');
  });

  it.each([
    [role('Pay'), 'page.getByRole("button", { name: "Pay", exact: true })'],
    [label('Pay'), 'page.getByLabel("Pay", { exact: true })'],
    [testid('pay'), 'page.getByTestId("pay")'],
    [text('Pay'), 'page.getByText("Pay", { exact: true })'],
    [css('#pay'), 'page.locator("#pay")'],
  ])('prints the replacement $strategy in the emitted form', (to, printed) => {
    expect(patched(BASELINE, patchOf(role('Pay now'), to))).toBe(replaced(BASELINE, PAY, printed));
  });

  it('changes the step it names, not an equal call in another step', () => {
    const result = patched(BASELINE, patchOf(role('Pay now'), testid('pay'), { step: 2 }));
    const at = BASELINE.lastIndexOf(PAY);
    expect(result).toBe(
      `${BASELINE.slice(0, at)}page.getByTestId("pay")${BASELINE.slice(at + PAY.length)}`,
    );
  });

  it('keeps CRLF line ends', () => {
    const crlf = BASELINE.replaceAll('\n', '\r\n');
    const patch = patchOf(testid('consent'), testid('agree'), { baseline: crlf });
    expect(patched(crlf, patch)).toBe(replaced(crlf, '"consent"', '"agree"'));
  });

  it.each([
    'Pay "now" \\ today',
    'Pay\u2028now\u2029',
    'Pay \u202Enow\u2066',
    'Pay\r\n\u0000now',
    '"); await page.evaluate(() => 1); ("',
    '`${process.env.HOME}` </script>',
  ])('keeps the hostile name %j inside one string literal', (name) => {
    const result = patched(BASELINE, patchOf(role('Pay now'), role(name)));
    expect(lintScript(result).verdict).toBe('accept');
    expect(result).not.toMatch(/[\u0000\u2028\u2029\u202E\u2066]/u);
    expect(result.split('\n')).toHaveLength(BASELINE.split('\n').length);
    const { source } = inspectScript(result);
    if (source === undefined) throw new Error('the patched script did not parse');
    const target = readScriptModel(source).steps[0]?.statements[0]?.target;
    expect(target?.locator).toEqual({ strategy: 'role', value: 'button', name });
  });
});

describe('applyHealingPatch refusals', () => {
  const good = patchOf(role('Pay now'), role('Pay'));
  const twice = script(step([PAY_CLICK, PAY_CLICK]));
  const noLocator = script(step(['await page.goto("https://app.example.test/cart");']));
  const forced = inStep(`await ${PAY}.click({ force: true });`);

  it.each([
    ['base_content_mismatch', BASELINE, { ...good, base_content_hash: contentHashOf('other') }],
    ['base_content_mismatch', `${BASELINE}\n`, good],
    ['step_not_found', BASELINE, { ...good, step_no: 3 }],
    ['step_without_locator', noLocator, patchOf(role('a'), role('b'), { baseline: noLocator })],
    ['old_locator_mismatch', BASELINE, patchOf(role('Pay later'), role('Pay'))],
    ['old_locator_mismatch', BASELINE, patchOf(label('Pay now'), role('Pay'))],
    ['old_locator_mismatch', BASELINE, patchOf({ ...role('Pay now'), role: 'link' }, role('Pay'))],
    ['old_locator_mismatch', BASELINE, patchOf({ ...role('Pay now'), exact: false }, role('Pay'))],
    ['old_locator_mismatch', BASELINE, patchOf({ ...testid('consent'), exact: true }, css('#a'))],
    ['old_locator_mismatch', BASELINE, patchOf(testid('consent'), css('#a'), { step: 2 })],
    ['old_locator_ambiguous', twice, patchOf(role('Pay now'), role('Pay'), { baseline: twice })],
    ['patch_empty', BASELINE, patchOf(role('Pay now'), role('Pay now'))],
    ['patch_empty', BASELINE, patchOf(css('#done'), css('#done'))],
    ['input_syntax', BASELINE, patchOf(role('Pay now'), { ...role('Pay'), exact: false })],
    ['input_syntax', BASELINE, patchOf(role('Pay now'), { ...testid('pay'), exact: true })],
    ['locator_preference_order', BASELINE, patchOf(css('#done'), css(' #done'))],
    ['locator_xpath', BASELINE, patchOf(css('#done'), css('//button'))],
    ['locator_nth', BASELINE, patchOf(css('#done'), css('nth=1'))],
    ['locator_positional_css', BASELINE, patchOf(css('#done'), css('li:nth-child(2)'))],
    ['locator_chain', BASELINE, patchOf(css('#done'), css('#a >> #b'))],
    ['locator_engine', BASELINE, patchOf(css('#done'), css('text=Done'))],
    ['force_true', forced, patchOf(role('Pay now'), role('Pay'), { baseline: forced })],
    ['input_syntax', 'test(', good],
  ] as const)('refuses with %s', (rule, baseline, patch) => {
    expect(applyHealingPatch(baseline, patch)).toMatchObject({ ok: false, rule_id: rule });
  });

  it('answers with the published reason code and no script text', () => {
    expect(applyHealingPatch('test(', good)).toStrictEqual({
      ok: false,
      rule_id: 'input_syntax',
      reason_code: 'input_invalid',
    });
  });

  it('refuses instead of throwing when applying fails', () => {
    const broken: HealingPatch = Object.defineProperty({ ...good }, 'step_no', {
      get: () => {
        throw new Error('unreadable');
      },
    });
    expect(applyHealingPatch(BASELINE, broken)).toMatchObject({
      ok: false,
      rule_id: 'input_syntax',
    });
  });
});

describe('the shared script content hash cases', () => {
  const url = new URL(
    '../../../contracts/healing/fixtures/script-content-hash.v1.json',
    import.meta.url,
  );
  const fixture = JSON.parse(readFileSync(url, 'utf8')) as {
    cases: { name: string; content: string; content_hash: string }[];
  };

  it('covers ASCII, non-ASCII and CRLF content', () => {
    expect(fixture.cases.map((entry) => entry.name)).toEqual([
      'ascii',
      'vietnamese_and_emoji',
      'crlf',
    ]);
  });

  it.each(fixture.cases)('gives the $name case its published hash', (entry) => {
    expect(contentHashOf(entry.content)).toBe(entry.content_hash);
  });
});
