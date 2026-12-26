import { describe, expect, it } from 'vitest';

import { UNBOUND_REASONS, unboundStepMessage } from './scriptText.js';
import {
  BASE,
  FULL_BODY,
  HEADER,
  inStep,
  mutate,
  script,
  step,
  violationsOf,
} from './grammar.testing.js';

import type { RuleId } from './rules.js';
import type { Violation } from './types.js';

/** A script that does something without depending on the base URL's origin. */
const acting = inStep('await page.getByTestId("save").click();');

function accepted(text: string): void {
  expect(violationsOf(text)).toEqual([]);
}

function refusal(text: string, rule: RuleId = 'closed_grammar'): Violation {
  const found = violationsOf(text);
  const match = found.find((violation) => violation.rule_id === rule);
  if (match === undefined) {
    throw new Error(`expected ${rule}, got ${JSON.stringify(found)}`);
  }
  return match;
}

function refusedAt(text: string, needle: string, rule: RuleId = 'closed_grammar'): void {
  const violation = refusal(text, rule);
  const position = text.indexOf(needle);
  if (position < 0) throw new Error(`needle missing: ${needle}`);
  expect(violation.position).toBe(position);
}

describe('grammarViolations accept', () => {
  it('accepts the full emitted baseline', () => {
    accepted(script(FULL_BODY));
  });

  it('accepts the baseline without header, annotation or leading goto', () => {
    accepted(script(FULL_BODY.slice(1), { header: false, annotation: false }));
  });

  it('accepts an opening with no steps, and a step with an empty body beside it', () => {
    const opening = `  await page.goto(${JSON.stringify(BASE)});`;
    accepted(script([opening]));
    accepted(script([opening, ...step([])]));
  });

  it('refuses a test that neither opens a page nor runs a statement', () => {
    for (const idle of [script([]), script(step([])), script([...step([]), ...step([])])]) {
      expect(violationsOf(idle)).toEqual([
        { rule_id: 'closed_grammar', position: idle.indexOf('{', idle.indexOf('=>')) },
      ]);
    }
  });

  it('accepts every unbound step reason', () => {
    for (const reason of UNBOUND_REASONS) {
      const line = `throw new Error(${JSON.stringify(unboundStepMessage(1, reason))});`;
      accepted(script(step([line])));
    }
  });

  it('accepts every locator kind with every operation', () => {
    const forms = [
      'page.getByRole("button", { name: "Pay", exact: true })',
      'page.getByLabel("Email", { exact: true })',
      'page.getByTestId("submit")',
      'page.getByText("Total", { exact: true })',
      'page.locator("#total")',
    ];
    const lines: string[] = [];
    for (const form of forms) {
      for (const action of ['click', 'check', 'uncheck', 'hover']) {
        lines.push(`await ${form}.${action}();`);
      }
      lines.push(`await ${form}.fill("value");`);
      lines.push(`await ${form}.selectOption("option");`);
      lines.push(`await expect(${form}).toBeVisible();`);
      lines.push(`await expect(${form}).toBeHidden();`);
      lines.push(`await expect(${form}).toHaveValue("value");`);
    }
    lines.push(`await page.goto(${JSON.stringify(BASE)});`);
    lines.push(`await expect(page).toHaveURL(${JSON.stringify(BASE)});`);
    accepted(script(step(lines)));
  });

  it('accepts an http base URL on its own origin', () => {
    const base = 'http://app.example.test:4310';
    const body = [
      `  await page.goto(${JSON.stringify(`${base}/base/`)});`,
      ...step([`await expect(page).toHaveURL(${JSON.stringify(`${base}/base/next`)});`]),
    ];
    accepted(script(body, { base }));
  });

  it('accepts a base URL with a path and a same-origin path', () => {
    const base = `${BASE}/base/`;
    const body = step([`await page.goto(${JSON.stringify(`${BASE}/other`)});`]);
    accepted(script(body, { base }));
  });
});

describe('grammarViolations import and top level', () => {
  it('refuses an aliased, default or type-only import', () => {
    const base = acting;
    refusedAt(mutate(base, 'expect, test', 'expect as e, test'), 'import { expect as e, test }');
    refusedAt(
      mutate(base, 'import { expect, test }', 'import pw, { expect, test }'),
      'import pw, { expect, test }',
    );
    refusedAt(mutate(base, 'import { expect', 'import type { expect'), 'import type { expect');
  });

  it('refuses a quoted module specifier and an escaped import name', () => {
    const base = acting;
    refusedAt(mutate(base, "'@playwright/test'", '"@playwright/test"'), '"@playwright/test"');
    refusedAt(mutate(base, 'test }', 't\\u0065st }'), 'import { expect, t\\u0065st }');
  });

  it('refuses a second import, a second test.use and a second test', () => {
    const base = acting;
    const extraImport = mutate(
      base,
      "import { expect, test } from '@playwright/test';",
      "import { expect, test } from '@playwright/test';\nimport { test } from '@playwright/test';",
    );
    refusedAt(extraImport, "import { test } from '@playwright/test';");
    const secondUse = mutate(
      base,
      'test.use({ baseURL: "https://app.example.test" });',
      'test.use({ baseURL: "https://app.example.test" });\ntest.use({ baseURL: "https://app.example.test" });',
    );
    expect(violationsOf(secondUse).length).toBeGreaterThan(1);
    const secondUseAt = secondUse.indexOf('test.use', secondUse.indexOf('test.use') + 1);
    expect(refusal(secondUse).position).toBe(secondUseAt);
    refusedAt(`${base}test("again", async ({ page }) => {});\n`, 'test("again"');
  });

  it('refuses statements out of order and missing statements', () => {
    const base = acting;
    const swapped = base.replace(/(import [^\n]+\n\n)(test\.use[^\n]+\n)/, '$2\n$1');
    refusedAt(swapped, 'test.use({ baseURL');
    expect(violationsOf(swapped)).toHaveLength(2);
    const onlyImport = `${HEADER}\nimport { expect, test } from '@playwright/test';\n`;
    expect(violationsOf(onlyImport)).toHaveLength(1);
  });

  it('refuses extra options on test.use and extra keys on the annotation', () => {
    const extraBase = mutate(acting, 'baseURL:', 'baseURL: "https://a.example.test", other:');
    refusedAt(extraBase, 'test.use({ baseURL: "https://a.example.test", other:');
    const extraAnnotation = mutate(
      acting,
      'description: "case-1" } }',
      'description: "c", x: 1 } }',
    );
    refusedAt(extraAnnotation, '{ type: "evidgate.id", description: "c", x: 1 }');
    const wrongAnnotation = mutate(acting, 'type: "evidgate.id"', 'type: "other"');
    refusedAt(wrongAnnotation, '"other"');
  });
});

describe('grammarViolations test and step shape', () => {
  it('refuses a destructured, renamed, defaulted, rest or plain page parameter', () => {
    const base = acting;
    for (const param of [
      '{ page, extra }',
      '{ page: p }',
      '{ page = p }',
      '{ ...page }',
      'page',
      '{}',
    ]) {
      expect(violationsOf(mutate(base, '({ page })', `(${param})`)).length).toBeGreaterThan(0);
    }
    refusedAt(
      mutate(base, 'async ({ page })', 'async ({ page }: { page: object })'),
      'async ({ page }: { page: object })',
    );
    refusedAt(mutate(base, 'async ({ page })', '({ page })'), '({ page })');
  });

  it('refuses a statement in the test body that is not a leading goto or a step', () => {
    const added = mutate(
      acting,
      'async ({ page }) => {',
      'async ({ page }) => {\n  const extra = 1;',
    );
    refusedAt(added, 'const extra = 1;');
    const calls = script([
      `  await page.goto(${JSON.stringify(BASE)});`,
      `  await page.goto(${JSON.stringify(BASE)});`,
    ]);
    const second = calls.indexOf('await page.goto', calls.indexOf('await page.goto') + 1);
    expect(refusal(calls).position).toBe(second);
    refusedAt(
      script(['  await expect(page).toHaveURL("https://app.example.test");']),
      'await expect(page).toHaveURL',
    );
  });

  it('refuses a statement after an unbound throw', () => {
    const text = script(
      step([
        `throw new Error(${JSON.stringify(unboundStepMessage(1, 'no_candidate'))});`,
        `await page.goto(${JSON.stringify(BASE)});`,
      ]),
    );
    refusedAt(text, 'await page.goto("https://app.example.test");\n  });');
  });

  it('refuses a throw that is not the unbound message', () => {
    refusedAt(inStep('throw new Error("boom");'), '"boom"');
    refusedAt(inStep('throw "boom";'), '"boom"');
    refusedAt(inStep('throw new Error();'), 'new Error()');
  });

  it('refuses template literals in a step', () => {
    refusedAt(inStep('await page.goto(`https://app.example.test`);'), '`https://app.example.test`');
    refusedAt(
      mutate(script(step(['await page.locator("#a").click();'])), '"step"', '`step`'),
      'await test.step(`step`',
    );
  });

  it('refuses computed and optional member access', () => {
    refusedAt(inStep('await page["getByTestId"]("a").click();'), 'page["getByTestId"]');
    refusedAt(inStep('await page.locator("#a")["click"]();'), 'await page.locator("#a")["click"]');
    refusedAt(inStep('await page.locator("#a")?.click();'), 'await page.locator("#a")?.click');
    refusedAt(
      inStep('await expect?.(page).toHaveURL("https://app.example.test");'),
      'expect?.(page).toHaveURL',
    );
    refusedAt(inStep('await page.getByTestId("a")!.click();'), 'page.getByTestId("a")!');
  });

  it('refuses escaped identifiers and quoted keys', () => {
    refusedAt(inStep('await p\\u0061ge.goto("https://app.example.test");'), 'p\\u0061ge');
    refusedAt(
      inStep('await page.g\\u006fto("https://app.example.test");'),
      'await page.g\\u006fto',
    );
    refusedAt(
      inStep('await expect(page.getByText("x", { "exact": true })).toBeVisible();'),
      'page.getByText("x", { "exact": true })',
    );
  });

  it('refuses type assertions', () => {
    refusedAt(
      inStep('await page.goto("https://app.example.test" as string);'),
      '"https://app.example.test" as string',
    );
  });

  it('refuses a concatenation or a non-literal string', () => {
    refusedAt(
      inStep('await page.goto("https://app.example.test" + "");'),
      '"https://app.example.test" + ""',
    );
    refusedAt(inStep('await page.getByTestId("a" + "b").click();'), 'page.getByTestId("a" + "b")');
    refusedAt(inStep('await page.goto(where);'), 'where');
    refusedAt(
      inStep('await page.getByTestId(String("a")).click();'),
      'page.getByTestId(String("a"))',
    );
  });

  it('refuses eval, require, dynamic import and page.evaluate', () => {
    for (const line of [
      'await eval("1");',
      'await require("fs");',
      'await import("node:fs");',
      'await page.evaluate(() => 1);',
      'await page.waitForURL("https://app.example.test");',
      'await page.goto("https://app.example.test", { timeout: 1 });',
    ]) {
      expect(violationsOf(inStep(line)).length, line).toBeGreaterThan(0);
    }
    refusedAt(inStep('await page.evaluate(() => 1);'), 'await page.evaluate');
  });

  it('refuses .or() chains and extra options', () => {
    const orLine =
      'await page.getByRole("button", { name: "A", exact: true }).or(page.getByRole("button", { name: "B", exact: true })).click();';
    refusedAt(inStep(orLine), 'page.getByRole("button", { name: "A", exact: true })');
    for (const line of [
      'await page.getByTestId("x", { exact: true }).click();',
      'await page.locator("#x", { hasText: "y" }).click();',
      'await page.getByRole("button", { name: "A", exact: true, includeHidden: true }).click();',
      'await expect(page).toHaveURL("https://app.example.test", { timeout: 1 });',
      'await expect(page.getByTestId("x")).toBeVisible("y");',
      'await page.getByTestId("x").fill("a", "b");',
    ]) {
      expect(violationsOf(inStep(line)).length, line).toBeGreaterThan(0);
    }
  });

  it('refuses a missing, false or reordered exact option', () => {
    for (const [line, at] of [
      [
        'await page.getByRole("button", { name: "A" }).click();',
        'page.getByRole("button", { name: "A" })',
      ],
      ['await page.getByLabel("Email").click();', 'page.getByLabel("Email")'],
      [
        'await page.getByText("Total", { exact: false }).click();',
        'page.getByText("Total", { exact: false })',
      ],
      [
        'await page.getByRole("button", { exact: true, name: "A" }).click();',
        'page.getByRole("button", { exact: true, name: "A" })',
      ],
      [
        'await page.getByRole("button", { name: "A", exact: 1 }).click();',
        'page.getByRole("button", { name: "A", exact: 1 })',
      ],
    ] as const) {
      refusedAt(inStep(line), at);
    }
  });
});

describe('grammarViolations URLs', () => {
  it('refuses off-origin, non-http, relative and credentialed URLs', () => {
    for (const url of [
      'https://other.example.test/checkout',
      'http://app.example.test/checkout',
      'https://app.example.test:8443/checkout',
      'javascript:alert(1)',
      'data:text/html,hi',
      '/checkout',
      ['https://user', 'pass@app.example.test/'].join(':'),
      ' https://app.example.test/',
      'https://app.example.test\\@other.example.test/',
    ]) {
      expect(
        violationsOf(inStep(`await page.goto(${JSON.stringify(url)});`)).length,
        url,
      ).toBeGreaterThan(0);
      expect(
        violationsOf(inStep(`await expect(page).toHaveURL(${JSON.stringify(url)});`)).length,
        url,
      ).toBeGreaterThan(0);
    }
  });

  it('refuses an invalid base URL', () => {
    for (const base of [
      'javascript:alert(1)',
      'ftp://app.example.test/',
      ['https://u', 'p@app.example.test/'].join(':'),
      '',
    ]) {
      expect(violationsOf(script([], { base })).length, base).toBeGreaterThan(0);
    }
  });

  it('refuses a goto off the base origin with a position at the URL', () => {
    const url = 'https://other.example.test/x';
    refusedAt(inStep(`await page.goto(${JSON.stringify(url)});`), JSON.stringify(url));
  });
});

describe('grammarViolations comments', () => {
  const clean = acting;

  it('accepts the header alone and refuses a wrong or displaced header', () => {
    accepted(clean);
    refusedAt(mutate(clean, '0f1e2d3c', '0F1E2D3C'), '// evidgate.script: 0F1E2D3C');
    refusedAt(mutate(clean, HEADER, `${HEADER} extra`), HEADER);
    refusedAt(`\n${clean}`, HEADER);
    refusedAt(`\uFEFF${clean}`, HEADER);
    refusedAt(clean.replace(HEADER, '// @ts-ignore'), '// @ts-ignore');
  });

  it('refuses every comment kind and a shebang', () => {
    const cases: [string, string][] = [
      ['shebang', `#!/usr/bin/env node\n${clean}`],
      ['ts-ignore', mutate(clean, `${HEADER}\n`, `${HEADER}\n// @ts-ignore\n`)],
      ['eslint-disable', mutate(clean, `${HEADER}\n`, `${HEADER}\n/* eslint-disable */\n`)],
      ['triple-slash', mutate(clean, `${HEADER}\n`, `${HEADER}\n/// <reference types="node" />\n`)],
      ['second line comment', mutate(clean, `${HEADER}\n`, `${HEADER}\n// note\n`)],
      ['trailing comment', mutate(clean, "test';\n", "test'; // trailing\n")],
      [
        'block comment in step',
        inStep('/* hidden */ await page.goto("https://app.example.test");'),
      ],
      ['comment after code', `${clean}// tail\n`],
    ];
    for (const [name, text] of cases) {
      const found = violationsOf(text);
      expect(found.length, name).toBeGreaterThan(0);
      expect(found[0]?.rule_id, name).toBe('closed_grammar');
    }
    refusedAt(cases[0]?.[1] ?? '', '#!/usr/bin/env node');
    refusedAt(cases[1]?.[1] ?? '', '// @ts-ignore');
    refusedAt(cases[5]?.[1] ?? '', '// trailing');
    refusedAt(cases[7]?.[1] ?? '', '// tail');
  });

  it('refuses a comment after a malformed template without crashing', () => {
    const text = inStep('await page.goto(`// not a comment`); // real');
    expect(violationsOf(text).length).toBeGreaterThan(0);
  });
});

describe('grammarViolations bounds', () => {
  it('caps the returned list at 100', () => {
    const comments = '// c\n'.repeat(120);
    const text = mutate(acting, `${HEADER}\n`, `${HEADER}\n${comments}`);
    const found = violationsOf(text);
    expect(found).toHaveLength(100);
    expect(found[0]?.position).toBe(HEADER.length + 1);
  });

  it('refuses a deeply nested argument without exhausting the stack', () => {
    const nested = `${'['.repeat(30)}${']'.repeat(30)}`;
    const found = violationsOf(inStep(`await page.goto(${nested});`));
    expect(found.length).toBe(1);
    expect(found[0]?.rule_id).toBe('closed_grammar');
  });

  it('reports a locator refusal with its own rule id', () => {
    refusedAt(
      inStep('await page.locator("div:nth-child(2)").click();'),
      'page.locator("div:nth-child(2)").click',
      'locator_positional_css',
    );
    refusedAt(
      inStep('await page.getByRole("Button", { name: "A", exact: true }).click();'),
      'page.getByRole("Button"',
      'locator_preference_order',
    );
    refusedAt(
      inStep('await page.getByTestId("").click();'),
      'page.getByTestId("")',
      'locator_preference_order',
    );
  });
});
