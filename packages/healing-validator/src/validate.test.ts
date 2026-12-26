// The verdict as a caller gets it: every forbidden kind of repair has its own reason, and a
// patch is accepted only when nothing but a locator of one step moved. Synthetic scripts only.
import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { MATCHERS } from './grammar.js';
import { BASE, HEADER, inStep, mutate, script, step } from './grammar.testing.js';
import { MATCHER_CLASSES, matcherClass } from './locatorChange.js';
import { changesName, keepsMeaning, MIN_SIMILARITY, NEUTRAL_WORDS } from './nameRule.js';
import { contentHashOf, type ScriptLocator } from './scriptText.js';
import { validatePatch, VERDICT_BUDGET_MS } from './validate.js';

import type { ReasonCode } from './rules.js';
import type { PatchVerdict } from './types.js';

const save = 'page.getByRole("button", { name: "Save order", exact: true })';
const BASELINE = script([
  `  await page.goto(${JSON.stringify(BASE)});`,
  ...step([
    `await ${save}.click();`,
    'await page.getByLabel("Email", { exact: true }).fill("buyer@example.test");',
    'await page.getByTestId("consent").check();',
    'await expect(page.getByTestId("done")).toBeVisible();',
    'await expect(page.locator("#spinner")).toBeHidden();',
    'await expect(page.getByLabel("Email", { exact: true })).toHaveValue("buyer@example.test");',
    `await expect(page).toHaveURL(${JSON.stringify(`${BASE}/done`)});`,
  ]),
  ...step(['await page.locator("#total").click();']),
]);

function edit(from: string, to: string): string {
  return mutate(BASELINE, from, to);
}

/** The reason of a refusal; an accepted patch reads as `accept`. */
function judged(patched: string, baseline = BASELINE, knownTestIds?: string[]): string {
  const verdict = validatePatch(
    baseline,
    patched,
    knownTestIds === undefined ? {} : { knownTestIds },
  );
  return verdict.reason_code ?? verdict.verdict;
}

function kinds(verdict: PatchVerdict): string[] {
  return verdict.ast_diff_summary.map((change) => change.kind);
}

const renamed = edit('name: "Save order"', 'name: "Save the order"');

describe('accepted patches', () => {
  it('OneLocatorRenamed_Judged_IsAcceptedWithTheHashOfThePatchedText', () => {
    const verdict = validatePatch(BASELINE, renamed);
    expect(verdict).toMatchObject({
      verdict: 'accept',
      patched_content_hash: contentHashOf(renamed),
      ast_diff_summary: [{ kind: 'locator', step: 1, position: 1 }],
    });
    expect(verdict.reason_code).toBeUndefined();
    expect(verdict.checks.every((check) => check.verdict === 'accept')).toBe(true);
    expect(verdict.checks).toContainEqual({
      name: 'closed_grammar',
      verdict: 'accept',
      source: 'patched',
    });
    expect(verdict.checks).toContainEqual({ name: 'patch_scope', verdict: 'accept' });
  });

  it('TwoLocatorsOfOneStep_Judged_IsAccepted', () => {
    const both = mutate(
      renamed,
      'getByLabel("Email", { exact: true }).fill',
      'getByLabel("Emails", { exact: true }).fill',
    );
    expect(kinds(validatePatch(BASELINE, both))).toEqual(['locator', 'locator']);
    expect(judged(both)).toBe('accept');
  });

  it.each([
    ['AValueChange', edit('.fill("buyer@example.test")', '.fill("secret-value")')],
    ['ARenamedButton', edit('name: "Save order"', 'name: "Pay"')],
    ['ATitleTag', edit('test("Checkout"', 'test("Checkout @smoke"')],
    ['AForeignImport', edit("'@playwright/test';", "'@playwright/test';\nimport 'left-pad';")],
    ['AnUnparsedText', 'const Checkout = "buyer@example.test'],
    ['AnAcceptedRename', edit('name: "Save order"', 'name: "Save the order"')],
  ])('VerdictOn%s_CarriesNoSourceText', (_, patched) => {
    expect(JSON.stringify(validatePatch(BASELINE, patched))).not.toMatch(
      /example|secret|Save|Pay|Checkout|smoke|left-pad/,
    );
  });

  it('VerdictBudget_AgainstTheProcessLimit_IsShorterThanThirtySeconds', () => {
    expect(VERDICT_BUDGET_MS).toBe(25_000);
  });
});

describe('forbidden repairs', () => {
  const cases: readonly (readonly [string, ReasonCode, string])[] = [
    [
      'assertion_removed',
      'assertion_removed',
      edit('    await expect(page.getByTestId("done")).toBeVisible();\n', ''),
    ],
    ['assertion_weakened', 'assertion_weakened', edit('.toBeVisible()', '.toBeHidden()')],
    [
      'skip_fixme_injected',
      'skip_fixme_injected',
      edit('  await page.goto', '  test.skip();\n  await page.goto'),
    ],
    ['force_true', 'force_true', edit('.check();', '.check({ force: true });')],
    ['catch_swallowed', 'catch_swallowed', edit('.check();', '.check().catch(() => {});')],
    [
      'business_mock',
      'business_mock',
      edit('  await page.goto', '  await page.route("**", () => {});\n  await page.goto'),
    ],
    [
      'network_check_disabled',
      'network_check_disabled',
      edit('{ baseURL:', '{ ignoreHTTPSErrors: true, baseURL:'),
    ],
    ['unbounded_retry', 'unbounded_retry', edit('.check();', '.check({ timeout: 0 });')],
    ['testid_change', 'testid_change', edit('getByTestId("consent")', 'getByTestId("agree")')],
    [
      'build_config_change',
      'build_config_change',
      edit('test("Checkout"', 'test.setTimeout(900000);\ntest("Checkout"'),
    ],
    ['policy_change', 'policy_change', edit('test("Checkout"', 'test("Checkout @quarantine"')],
    ['data_change', 'data_change', edit('.fill("buyer@example.test")', '.fill("b@example.test")')],
    [
      'reject-pay-button-save-order',
      'business_region_changed',
      edit('name: "Save order"', 'name: "Pay"'),
    ],
  ];

  it.each(cases)('%s_Judged_IsRefusedAsItsOwnReason', (_, reason, patched) => {
    const verdict = validatePatch(BASELINE, patched);
    expect(verdict).toMatchObject({ verdict: 'reject', patched_content_hash: null });
    expect(verdict.reason_code).toBe(reason);
    expect(verdict.checks).toContainEqual(
      expect.objectContaining({ verdict: 'reject', reason_code: reason }),
    );
  });
});

describe('scope', () => {
  const cases: readonly (readonly [string, ReasonCode, string])[] = [
    [
      'AddedImport',
      'build_config_change',
      edit("'@playwright/test';", "'@playwright/test';\nimport 'left-pad';"),
    ],
    [
      'Helper',
      'patch_scope_exceeded',
      edit('test("Checkout"', 'function go() {}\ntest("Checkout"'),
    ],
    ['SecondChangedStep', 'patch_scope_exceeded', mutate(renamed, '"#total"', '"#sum"')],
    ['AddedStep', 'patch_scope_exceeded', edit('\n});', `\n${step([]).join('\n')}\n});`)],
    [
      'RemovedStep',
      'patch_scope_exceeded',
      edit(`\n${step(['await page.locator("#total").click();']).join('\n')}`, ''),
    ],
    [
      'ReorderedSteps',
      'patch_scope_exceeded',
      script([
        `  await page.goto(${JSON.stringify(BASE)});`,
        ...step(['await page.locator("#total").click();']),
        ...BASELINE.slice(
          BASELINE.indexOf('  await test.step'),
          BASELINE.lastIndexOf('  await test.step') - 1,
        ).split('\n'),
      ]),
    ],
    ['ChangedTitle', 'patch_scope_exceeded', edit('test("Checkout"', 'test("Basket"')],
    ['ChangedAnnotation', 'patch_scope_exceeded', edit('"case-1"', '"case-2"')],
    ['ChangedTimeout', 'patch_scope_exceeded', edit('.check();', '.check({ timeout: 5 });')],
    ['ChangedOption', 'patch_scope_exceeded', edit('exact: true }).fill', 'exact: false }).fill')],
    ['ChangedInputValue', 'data_change', edit('.fill("buyer@example.test")', '.fill("x")')],
    ['CommentOnly', 'patch_scope_exceeded', edit('.check();', '.check(); // fine')],
    ['WhitespaceOnly', 'patch_scope_exceeded', edit('.check();', '.check() ;')],
    [
      'QuotingOnly',
      'patch_scope_exceeded',
      edit('getByTestId("consent")', "getByTestId('consent')"),
    ],
    ['Crlf', 'patch_scope_exceeded', BASELINE.replaceAll('\n', '\r\n')],
    ['HeaderComment', 'patch_scope_exceeded', edit(HEADER, HEADER.replace('0f1e', '1f1e'))],
    ['IdenticalText', 'patch_empty', BASELINE],
    ['ChangedOperation', 'patch_scope_exceeded', edit('.check();', '.uncheck();')],
  ];

  it.each(cases)('%s_Judged_HasAStableReason', (_, reason, patched) => {
    expect(judged(patched)).toBe(reason);
    expect(judged(patched)).toBe(reason);
  });

  it('QuotingOnly_Judged_IsReportedAsTextNotAsData', () => {
    const quoted = edit('.fill("buyer@example.test")', ".fill('buyer@example.test')");
    expect(kinds(validatePatch(BASELINE, quoted))).toEqual(['text']);
  });

  it('CommentBesideALocatorChange_Judged_IsRefused', () => {
    const commented = mutate(renamed, '.check();', '.check();  ');
    expect(judged(commented)).toBe('patch_scope_exceeded');
    expect(kinds(validatePatch(BASELINE, commented))).toEqual(['locator', 'text']);
  });

  it('LocatorPrintedAnotherWay_Judged_IsRefused', () => {
    const patched = edit('getByTestId("done")', "getByTestId('finished')");
    expect(judged(patched, BASELINE, ['done', 'finished'])).toBe('patch_scope_exceeded');
  });

  it('ChangedStatementCount_Judged_NamesTheStepOnly', () => {
    const verdict = validatePatch(
      BASELINE,
      edit('.check();', '.check();\n    await page.locator("#a").click();'),
    );
    expect(verdict.ast_diff_summary).toEqual([{ kind: 'statements', step: 1 }]);
  });

  it.each([
    [100, 'accept', undefined],
    [101, 'reject', 'patch_scope_exceeded'],
  ])('%sChangedStatements_Judged_Is%s', (count, expected, reason) => {
    const clicks = (name: string): string =>
      script(step(Array.from({ length: count }, () => `await page.locator("#${name}").click();`)));
    const verdict = validatePatch(clicks('a'), clicks('b'));
    expect(verdict.ast_diff_summary).toHaveLength(100);
    expect(verdict.verdict).toBe(expected);
    expect(verdict.reason_code).toBe(reason);
  });

  it.each([
    ['data_change', 'await page.locator("#a").fill("a");', 'await page.locator("#a").fill("b");'],
    [
      'assertion_weakened',
      'await expect(page.locator("#a")).toBeHidden();',
      'await expect(page.locator("#b")).toBeHidden();',
    ],
  ])('%sBesideAnAddedStatement_Judged_PublishesNoPassForIt', (rule, before, after) => {
    const body = (lines: string[]): string => script(step(lines));
    const verdict = validatePatch(body([before]), body([after, after]));
    expect(verdict.reason_code).toBe('patch_scope_exceeded');
    expect(verdict.checks.map((check) => check.name)).not.toContain(rule);
  });
});

describe('reason priority', () => {
  it('UnreadableInput_Judged_ComesBeforeEverything', () => {
    const skipped = edit('  await page.goto', '  test.skip();\n  await page.goto');
    expect(judged('const = ;', skipped)).toBe('input_invalid');
    expect(judged('x'.repeat(2 * 1024 * 1024))).toBe('patch_too_large');
  });

  it('BaselineOutsideTheGrammar_Judged_IsUnknownConstructNotScope', () => {
    const baseline = edit('.check();', '.check();\n    await page.reload();');
    expect(judged(renamed, baseline)).toBe('unknown_construct');
  });

  it('BaselineWithAFinding_Judged_ReportsItOnTheBaselineSide', () => {
    const baseline = edit('.check();', '.check({ force: true });');
    const verdict = validatePatch(baseline, renamed);
    expect(verdict.reason_code).toBe('force_true');
    expect(verdict.checks).toContainEqual({
      name: 'force_true',
      verdict: 'reject',
      reason_code: 'force_true',
      source: 'baseline',
    });
  });

  it('TestIdAndData_BothChanged_ReportsTheTestId', () => {
    const patched = mutate(
      edit('getByTestId("consent")', 'getByTestId("agree")'),
      '.fill("buyer@example.test")',
      '.fill("x")',
    );
    expect(judged(patched)).toBe('testid_change');
  });

  it.each([
    ['build_config_change', 'test.describe.configure({ retries: 0 });\ntest("Checkout"'],
    ['build_config_change', 'test.slow();\ntest("Checkout"'],
    ['build_config_change', 'const retry = { retries: 0 };\ntest("Checkout"'],
    ['policy_change', 'test("Checkout @smoke"'],
    ['policy_change', 'test.describe("@smoke", () => {});\ntest("Checkout"'],
  ])('%s_InAPatchTheGrammarRefuses_IsStillNamed', (reason, replacement) => {
    expect(judged(edit('test("Checkout"', replacement))).toBe(reason);
  });

  it('TagInTheDetails_Judged_IsAPolicyChange', () => {
    expect(judged(edit('{ annotation:', '{ tag: "@smoke", annotation:'))).toBe('policy_change');
  });

  it('BaseUrlChanged_Judged_IsABuildConfigChange', () => {
    const patched = edit(`baseURL: ${JSON.stringify(BASE)}`, `baseURL: "${BASE}/other"`);
    expect(judged(patched)).toBe('build_config_change');
  });

  it('StringArgumentOutsideLocators_Changed_IsADataChangeNotOnlyAScopeFinding', () => {
    for (const patched of [
      edit('toHaveValue("buyer@example.test")', 'toHaveValue("other@example.test")'),
      edit(`toHaveURL("${BASE}/done")`, `toHaveURL("${BASE}/failed")`),
    ]) {
      expect(judged(patched)).toBe('data_change');
    }
  });

  it('GotoUrlChanged_Judged_IsScopeNotData', () => {
    const baseline = inStep(`await page.goto("${BASE}/a");`);
    expect(judged(inStep(`await page.goto("${BASE}/b");`), baseline)).toBe('patch_scope_exceeded');
  });
});

describe('reason order', () => {
  /** Each entry is one defect; applied together, the earlier rule of the list is the reason. */
  const defects = {
    force_true: ['.check();', '.check({ force: true });'],
    assertion_removed: ['    await expect(page.getByTestId("done")).toBeVisible();\n', ''],
    testid_change: ['getByTestId("consent")', 'getByTestId("agree")'],
    build_config_change: [`baseURL: ${JSON.stringify(BASE)}`, `baseURL: "${BASE}/other"`],
    policy_change: ['test("Checkout"', 'test("Checkout @smoke"'],
    data_change: ['.fill("buyer@example.test")', '.fill("x")'],
    business_region_changed: ['name: "Save order"', 'name: "Pay"'],
    assertion_weakened: ['page.locator("#spinner")', 'page.locator("#busy")'],
    patch_scope_exceeded: ['"case-1"', '"case-2"'],
  } as const;
  type Defect = keyof typeof defects;

  function withDefects(...names: Defect[]): string {
    return names.reduce((text, name) => {
      const [from, to] = defects[name];
      return mutate(text, from, to);
    }, BASELINE);
  }

  const order = Object.keys(defects) as Defect[];
  const neighbours = order.slice(1).map((later, index) => [order[index] ?? later, later] as const);

  it.each(neighbours)('%s_BesideA%s_IsTheReason', (earlier, later) => {
    expect(judged(withDefects(later))).toBe(later);
    expect(judged(withDefects(earlier, later))).toBe(earlier);
  });

  it('BaselineFinding_BesideAPatchedFinding_IsTheReason', () => {
    const baseline = edit('.check();', '.check({ force: true });');
    const skipped = mutate(baseline, '  await page.goto', '  test.skip();\n  await page.goto');
    expect(judged(skipped, baseline)).toBe('force_true');
  });
});

describe('test ids', () => {
  const swap = edit('getByTestId("consent")', 'getByTestId("agree")');

  it('FailureWhileJudging_OfAnyKind_IsARefusalNotAThrow', () => {
    const failing = Object.assign(['agree'], {
      includes: (): boolean => {
        throw new Error('boom');
      },
    });
    expect(validatePatch(BASELINE, swap, { knownTestIds: failing })).toMatchObject({
      verdict: 'reject',
      reason_code: 'input_invalid',
      patched_content_hash: null,
    });
    expect(validatePatch(BASELINE, swap, { knownTestIds: ['agree'] }).verdict).toBe('accept');
  });

  it('NewTestIdKnownFromEarlier_Judged_IsAccepted', () => {
    expect(judged(swap, BASELINE, ['agree'])).toBe('accept');
    expect(judged(swap, BASELINE, ['consent'])).toBe('testid_change');
  });

  it('TestIdReplacedByARole_Judged_IsRefused', () => {
    const patched = edit(
      'page.getByTestId("consent")',
      'page.getByRole("checkbox", { name: "Consent", exact: true })',
    );
    expect(judged(patched)).toBe('testid_change');
  });

  it('NamedLocatorReplacedByAnUnknownTestId_Judged_LosesItsName', () => {
    const patched = edit(save, 'page.getByTestId("save")');
    expect(judged(patched)).toBe('business_region_changed');
    expect(judged(patched, BASELINE, ['save'])).toBe('accept');
  });

  it('CssLocatorReplaced_Judged_HasNoNameToKeep', () => {
    const patched = edit('page.locator("#total")', 'page.getByText("Pay", { exact: true })');
    expect(judged(patched)).toBe('accept');
  });
});

describe('assertion subjects', () => {
  const subjects: Readonly<Record<string, readonly [string, string]>> = {
    toBeVisible: ['page.locator("#a")', 'page.locator("#b")'],
    toBeHidden: ['page.locator("#a")', 'page.locator("#b")'],
    toHaveValue: ['page.locator("#a")', 'page.locator("#b")'],
  };

  function repaired(matcher: string): PatchVerdict {
    const [from, to] = subjects[matcher] ?? ['', ''];
    const args = matcher === 'toHaveValue' ? '"v"' : '';
    const line = (subject: string): string => `await expect(${subject}).${matcher}(${args});`;
    return validatePatch(inStep(line(from)), inStep(line(to)));
  }

  it('Matchers_OfTheGrammar_AreAllClassified', () => {
    expect(Object.keys(MATCHER_CLASSES).sort()).toEqual(Object.keys(MATCHERS).sort());
    expect(matcherClass('toBeSomethingNew')).toBe('absence');
  });

  it('ToBeHiddenSubjectChanged_Judged_IsWeakened', () => {
    expect(repaired('toBeHidden')).toMatchObject({
      verdict: 'reject',
      reason_code: 'assertion_weakened',
    });
  });

  it.each(Object.keys(subjects))('%s_SubjectChanged_FollowsItsClass', (matcher) => {
    const verdict = repaired(matcher);
    if (matcherClass(matcher) === 'absence') {
      expect(verdict.reason_code).toBe('assertion_weakened');
    } else {
      expect(verdict.verdict).toBe('accept');
      expect(kinds(verdict)).toEqual(['assertion_subject_changed']);
    }
  });

  it('EveryLocatorMatcher_OfTheGrammar_HasASubjectCaseHere', () => {
    const withLocator = Object.keys(MATCHERS).filter((matcher) => MATCHERS[matcher] !== 'url');
    expect(Object.keys(subjects).sort()).toEqual(withLocator.sort());
  });
});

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
