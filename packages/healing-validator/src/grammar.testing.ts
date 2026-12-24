// Synthetic scripts in the shapes the emitter prints, plus the helpers the grammar tests
// judge them with. Every value is fabricated (the example.test domain), never real data.
import { grammarViolations } from './grammar.js';
import { parseScript } from './parse.js';
import { unboundStepMessage } from './scriptText.js';

import type { Violation } from './types.js';

export const HEADER = '// evidgate.script: 0f1e2d3c-4b5a-4978-8a9b-0c1d2e3f4a5b';
export const BASE = 'https://app.example.test';
const CHECKOUT = 'https://app.example.test/checkout';

export interface ScriptOptions {
  readonly header?: boolean;
  readonly annotation?: boolean;
  readonly base?: string;
}

export function script(body: readonly string[], options: ScriptOptions = {}): string {
  const { header = true, annotation = true, base = BASE } = options;
  const details = annotation
    ? `{ annotation: { type: "evidgate.id", description: "case-1" } }, `
    : '';
  return [
    ...(header ? [HEADER] : []),
    "import { expect, test } from '@playwright/test';",
    '',
    `test.use({ baseURL: ${JSON.stringify(base)} });`,
    '',
    `test("Checkout", ${details}async ({ page }) => {`,
    ...body,
    '});',
    '',
  ].join('\n');
}

export function step(lines: readonly string[]): string[] {
  return [
    '  await test.step("step", async () => {',
    ...lines.map((line) => `    ${line}`),
    '  });',
  ];
}

export const FULL_BODY: readonly string[] = [
  `  await page.goto(${JSON.stringify(BASE)});`,
  '  await test.step("open and fill", async () => {',
  `    await page.goto(${JSON.stringify(CHECKOUT)});`,
  `    await expect(page).toHaveURL(${JSON.stringify(CHECKOUT)});`,
  '    await page.getByRole("button", { name: "Pay now", exact: true }).click();',
  '    await page.getByLabel("Email", { exact: true }).fill("buyer@example.test");',
  '    await page.getByTestId("consent").check();',
  '    await page.getByTestId("consent").uncheck();',
  '    await page.getByTestId("consent").hover();',
  '    await page.getByText("Total", { exact: true }).selectOption("express");',
  '    await page.locator("#total").click();',
  '    await expect(page.getByTestId("done")).toBeVisible();',
  '    await expect(page.locator("#spinner")).toBeHidden();',
  '    await expect(page.getByLabel("Email", { exact: true })).toHaveValue("buyer@example.test");',
  '  });',
  '  await test.step("blocked", async () => {',
  `    throw new Error(${JSON.stringify(unboundStepMessage(2, 'no_candidate'))});`,
  '  });',
];

export function violationsOf(text: string): readonly Violation[] {
  const parsed = parseScript(text);
  if (!parsed.ok) throw new Error(`fixture did not parse: ${parsed.rule}`);
  return grammarViolations(parsed.source);
}

export function mutate(text: string, from: string, to: string): string {
  if (!text.includes(from)) throw new Error(`fixture missing: ${from}`);
  return text.replace(from, to);
}

export function inStep(line: string, extra: readonly string[] = []): string {
  return script(step([line, ...extra]));
}
