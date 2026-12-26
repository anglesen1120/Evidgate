// The lint as a caller sees it: the published rule list, the ways round a name-based check,
// and input built to break the parser.
import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { inStep, script, step, violationsOf } from './grammar.testing.js';
import { comparePatchDetectors } from './compare.js';
import { lintScript } from './lint.js';
import { MAX_SOURCE_BYTES } from './parse.js';
import { MAX_FINDINGS, REASON_SPEC_VERSION, RULES } from './rules.js';
import { validatePatch } from './validate.js';

const published = JSON.parse(
  readFileSync(
    new URL('../../../contracts/healing/validation-reasons.json', import.meta.url),
    'utf8',
  ),
) as { reason_spec_version: number; rules: unknown[] };

function reasons(text: string): string[] {
  return [...new Set(lintScript(text).findings.map((finding) => finding.reason_code))].sort();
}

const click = 'await page.getByTestId("save").click();';

describe('published rules', () => {
  it('ContractFile_ComparedWithTheCode_ListsTheSameRulesAndVersion', () => {
    expect(published.reason_spec_version).toBe(REASON_SPEC_VERSION);
    expect(published.rules).toEqual(RULES);
  });

  it('EveryRule_AcrossTheEntryPoints_IsReportedAsACheck', () => {
    const lint = lintScript(inStep(click)).checks.map((check) => check.name);
    const compare = comparePatchDetectors(inStep(click), inStep(click)).checks.map(
      (check) => check.name,
    );
    const verdict = validatePatch(inStep(click), inStep(click)).checks.map((check) => check.name);
    // A `patch` rule refuses a patch document before there is a patched text to judge.
    const judged = RULES.filter((rule) => rule.input !== 'patch').map((rule) => rule.rule_id);
    expect([...new Set([...lint, ...compare, ...verdict])].sort()).toEqual(judged.sort());
  });

  it('GrammarStoppedAtTheCap_Linted_IsNotReportedAsAccepted', () => {
    const many = Array.from(
      { length: MAX_FINDINGS + 1 },
      () => 'await page.locator("//a").click();',
    );
    const result = lintScript(script(step([...many, 'await page.reload();'])));
    expect(result.checks).toContainEqual({
      name: 'closed_grammar',
      verdict: 'reject',
      reason_code: 'unknown_construct',
    });
  });

  it('AcceptedScript_Linted_CarriesTheVersionAndNoReason', () => {
    const result = lintScript(inStep(click));
    expect(result).toMatchObject({ verdict: 'accept', reason_spec_version: REASON_SPEC_VERSION });
    expect(result.reason_code).toBeUndefined();
    expect(result.checks.every((check) => check.verdict === 'accept')).toBe(true);
  });
});

const bypasses: readonly (readonly [string, string, readonly string[]])[] = [
  ['alias of page', inStep('const p = page;', ['await p.reload();']), ['unknown_construct']],
  [
    'alias of test.skip',
    script(['  const s = test.skip;', '  s();', ...step([click])]),
    ['skip_fixme_injected', 'unknown_construct'],
  ],
  ['bracket access', inStep('await page["getByTestId"]("save").click();'), ['unknown_construct']],
  ['test["skip"]', inStep('test["skip"]();'), ['skip_fixme_injected', 'unknown_construct']],
  ['optional chaining', inStep('await page?.getByTestId("save").click();'), ['unknown_construct']],
  [
    'destructured page',
    inStep('const { getByTestId } = page;', ['await getByTestId("save").click();']),
    ['unknown_construct'],
  ],
  [
    'string concatenation',
    inStep('await page.locator("//" + "a").click();'),
    ['unknown_construct'],
  ],
  [
    'unicode escape in an identifier',
    inStep('await p\\u0061ge.getByTestId("save").click();'),
    ['unknown_construct'],
  ],
  [
    'unicode escape in a method name',
    inStep('await page.getByTestId("save").cl\\u0069ck();'),
    ['unknown_construct'],
  ],
  [
    'unicode escape in skip',
    inStep('test.sk\\u0069p();'),
    ['skip_fixme_injected', 'unknown_construct'],
  ],
  ['directive comment', inStep(`// @ts-ignore\n    ${click}`), ['unknown_construct']],
  ['lint comment', inStep(`${click} /* eslint-disable */`), ['unknown_construct']],
  [
    'nested function',
    inStep(`await (async () => { await page.getByTestId("save").click(); })();`),
    ['unknown_construct'],
  ],
  [
    'second import',
    `${script(step([click]))}import { readFile } from 'node:fs';\n`,
    ['unknown_construct'],
  ],
  [
    'second test',
    `${script(step([click]))}test("again", async ({ page }) => {});\n`,
    ['unknown_construct'],
  ],
  ['page.evaluate', inStep('await page.evaluate(() => 1);'), ['unknown_construct']],
  [
    'page.route',
    inStep('await page.route("**/*", (route) => route.abort());'),
    ['business_mock', 'network_check_disabled', 'unknown_construct'],
  ],
  ['try and catch', inStep(`try { ${click} } catch {}`), ['catch_swallowed', 'unknown_construct']],
  ['while loop', inStep(`while (true) { ${click} }`), ['unbounded_retry', 'unknown_construct']],
  [
    '.or()',
    inStep('await page.getByTestId("a").or(page.getByTestId("b")).click();'),
    ['unknown_construct'],
  ],
  [
    '.first()',
    inStep('await page.getByTestId("save").first().click();'),
    ['locator_nth', 'unknown_construct'],
  ],
  ['require', inStep('require("node:fs");'), ['unknown_construct']],
  ['eval', inStep('eval("1");'), ['unknown_construct']],
  ['dynamic import', inStep('await import("node:fs");'), ['unknown_construct']],
  ['template substitution', inStep('await page.goto(`${"x"}`);'), ['input_invalid']],
  ['type argument', inStep('await page.getByTestId<string>("a").click();'), ['input_invalid']],
  ['regular expression', inStep('await expect(page).toHaveURL(/checkout/);'), ['input_invalid']],
  [
    'positional css',
    inStep('await page.locator("li:nth-child(2)").click();'),
    ['locator_positional_css'],
  ],
  [
    'css last-of-type',
    inStep('await page.locator("li:last-of-type").click();'),
    ['locator_positional_css'],
  ],
  [
    'sibling combinator',
    inStep('await page.locator("ul > li + li").click();'),
    ['locator_positional_css'],
  ],
  [
    'css escape',
    inStep('await page.locator("li:\\\\6eth-child(2)").click();'),
    ['locator_positional_css'],
  ],
];

const xpathSpellings = [
  '//button',
  '/html/body/button',
  '..',
  '(//button)[1]',
  'xpath=//button',
  'XPath=//button',
  'xpath =//button',
  'css=div >> xpath=button',
  '*xpath=button',
];

describe('ways round a name-based check', () => {
  it.each(bypasses)('%s_Linted_IsRefusedWithItsReasons', (_name, text, expected) => {
    expect(reasons(text)).toEqual(expected);
  });

  it.each(xpathSpellings)('XPathSpelled%s_Linted_IsRefused', (selector) => {
    const text = inStep(`await page.locator(${JSON.stringify(selector)}).click();`);
    expect(lintScript(text).verdict).toBe('reject');
    expect(reasons(text).some((reason) => reason.startsWith('locator_'))).toBe(true);
  });
});

describe('text Playwright cannot load', () => {
  const unbound = 'throw new Error("evidgate: step 1 is unbound (no_candidate)");';
  const unloadable: readonly (readonly [string, string])[] = [
    ['LineBreakBeforeArrow', inStep(click).replace('async () =>', 'async ()\n=>')],
    ['ZeroWidthSpaceBetweenTokens', inStep(click.replace('await ', 'await \u200b'))],
    ['NextLineBetweenTokens', inStep(click.replace('await ', 'await \u0085'))],
    ['NoBreakSpaceInTheImport', inStep(click).replace('{ expect', '{\u00a0expect')],
  ];

  it.each(unloadable)('%s_TheGrammarAccepts_IsRefusedAsInvalid', (_, text) => {
    expect(violationsOf(text)).toEqual([]);
    expect(reasons(text)).toEqual(['input_invalid']);
  });

  it('LegacyOctalEscape_Linted_IsRefusedAsInvalid', () => {
    expect(reasons(inStep('await page.getByTestId("a").fill("\\01");'))).toEqual(['input_invalid']);
  });

  // The parser reads a bare `throw` and a second statement, so the grammar refuses it first.
  it('LineBreakAfterThrow_Linted_IsRefused', () => {
    expect(lintScript(inStep(unbound.replace('throw ', 'throw\n'))).verdict).toBe('reject');
    expect(lintScript(inStep(unbound)).verdict).toBe('accept');
  });

  it('CrlfScript_Linted_IsStillAccepted', () => {
    expect(lintScript(inStep(click).replaceAll('\n', '\r\n')).verdict).toBe('accept');
  });
});

const deep = (open: string, close: string): string =>
  `${open.repeat(100_000)}1${close.repeat(100_000)}`;

const hostile: readonly (readonly [string, string, string])[] = [
  ['over the size cap', 'a'.repeat(MAX_SOURCE_BYTES + 1), 'patch_too_large'],
  ['over the byte cap in two-byte text', 'é'.repeat(MAX_SOURCE_BYTES / 2 + 1), 'patch_too_large'],
  ['deeply nested parentheses', deep('(', ')'), 'input_invalid'],
  ['deeply nested blocks', deep('{', '}'), 'input_invalid'],
  ['deeply nested arrays', deep('[', ']'), 'input_invalid'],
  ['deeply nested templates', deep('`${', '}`'), 'input_invalid'],
  ['a long prefix operator chain', `${'!'.repeat(500_000)}1;`, 'input_invalid'],
  ['not TypeScript', '<html><body>not a script</body></html>', 'input_invalid'],
  ['empty', '', 'input_invalid'],
  ['whitespace only', ' \n\t', 'input_invalid'],
  ['a lone surrogate', `const a = "${'\ud800'}";`, 'input_invalid'],
  [
    'one huge literal on one line',
    `const a = "${'x'.repeat(MAX_SOURCE_BYTES - 20)}";`,
    'unknown_construct',
  ],
  ['very many statements', 'a;'.repeat(MAX_SOURCE_BYTES / 2), 'unknown_construct'],
  ['a long chain of member calls', `a${'.b()'.repeat(200_000)};`, 'unknown_construct'],
  // The parser reads each of these twice per level, so depth alone made them run for hours.
  ['nested async calls', `${'async('.repeat(40)}1${')'.repeat(40)};`, 'input_invalid'],
  ['nested arrow defaults', `${'(a='.repeat(62)}1${')'.repeat(62)};`, 'input_invalid'],
  ['nested type argument trials', `${'a<(x='.repeat(40)}1${')'.repeat(40)};`, 'input_invalid'],
  [
    'calls nested behind closers that do not match',
    `${'async(]'.repeat(40)}1${')'.repeat(40)};`,
    'input_invalid',
  ],
  [
    'calls nested after a quote inside a regular expression',
    `x = /'/; ${'async('.repeat(40)}1${')'.repeat(40)};`,
    'input_invalid',
  ],
  [
    'many groups at the deepest allowed level',
    `${'async('.repeat(6)}1${')'.repeat(6)};`.repeat(20_000),
    'unknown_construct',
  ],
  [
    'a long chain behind a long comment',
    `/*${' '.repeat(500_000)}*/a${'.skip'.repeat(100_000)};`,
    'skip_fixme_injected',
  ],
  [
    'a selector of unclosed brackets',
    `await page.locator("a${'['.repeat(1_000_000)}").click();`,
    'locator_positional_css',
  ],
  ['a long binary chain', `${'a+'.repeat(400_000)}a;`, 'unknown_construct'],
  [
    'a deeply nested conditional',
    `${'a?'.repeat(100_000)}1${':1'.repeat(100_000)};`,
    'input_invalid',
  ],
];

describe('hostile input', () => {
  // Megabyte inputs take seconds on a loaded runner; the limit only catches a hang.
  it.each(hostile)(
    '%s_Linted_IsAnsweredWithAReason',
    (_name, text, reason) => {
      const result = lintScript(text);
      expect(result.verdict).toBe('reject');
      expect(result.reason_code).toBe(reason);
      expect(result.findings.length).toBeLessThanOrEqual(MAX_FINDINGS);
    },
    60_000,
  );

  it('OrdinaryScript_AfterAParserOverflow_IsStillAccepted', () => {
    lintScript(`${'a?'.repeat(100_000)}1${':1'.repeat(100_000)};`);
    lintScript(`${'!'.repeat(500_000)}1;`);
    expect(lintScript(inStep(click)).findings).toEqual([]);
  });

  it('ScriptNamingModulesThatDoNotExist_Linted_IsJudgedWithoutLoadingThem', () => {
    const text = `import x from '/no/such/module';\n${script(step([click]))}`;
    expect(reasons(text)).toEqual(['unknown_construct']);
  });
});
