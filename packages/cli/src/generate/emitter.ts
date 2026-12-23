// Emits one deterministic Playwright spec body from bound steps. Untrusted text (case title,
// step text, accessible names, locator values, URLs) reaches the file only through a JSON
// string literal, so it can never become code, a comment or a second statement; the output
// carries no timestamp, random value or environment-dependent ordering.
import { CliError } from '../errors.js';

import type { BoundStep, Locator, Operation, StepReason } from './types.js';

const importLine = "import { expect, test } from '@playwright/test';";

/** Reasons a step can be `not_applicable`; any other reason on that state is malformed. */
const notApplicableReasons: Readonly<Partial<Record<StepReason, true>>> = {
  navigation_only: true,
  data_setup: true,
  assertion_on_absence: true,
};

/** Reasons a step can be `unbound`; `model_unmapped` is the model pass's, not the CLI's. */
const unboundReasons: Readonly<Partial<Record<StepReason, true>>> = {
  ambiguous_match: true,
  no_candidate: true,
  element_not_reached: true,
  origin_refused: true,
  model_unmapped: true,
  pre_check_failed: true,
  capture_unavailable: true,
};

const unicodeEscape = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/gu;
const rolePattern = /^[a-z]+$/;
const enginePrefix = /(^|[\s>+~,])(xpath|text|role|id|data-testid|internal:[\w-]+|nth)=/i;
const positionalCss = /:(nth-|first|last|eq\(|lt\(|gt\()/i;

export interface EmitInput {
  readonly title: string;
  /** The linked catalog case id, or `undefined` when the case has no single live link. */
  readonly testCaseId?: string | undefined;
  readonly baseUrl: string;
  readonly steps: readonly BoundStep[];
}

function malformed(message: string): CliError {
  return new CliError(message, { code: 'exploration_failed' });
}

function policy(message: string): CliError {
  return new CliError(message, { code: 'locator_policy_violation' });
}

function offOrigin(message: string): CliError {
  return new CliError(message, { code: 'origin_not_allowed' });
}

/**
 * A JavaScript string literal for an untrusted value. `JSON.stringify` handles quotes,
 * backslashes, control characters and lone surrogates; the remaining invisible code points
 * (line/paragraph separators and format characters such as bidi controls) are escaped as
 * UTF-16 units too, so the literal is one line and reads in a diff as it executes.
 */
function literal(value: string): string {
  return JSON.stringify(value).replace(unicodeEscape, (character) => {
    let escaped = '';
    for (let index = 0; index < character.length; index += 1) {
      escaped += `\\u${character.charCodeAt(index).toString(16).padStart(4, '0')}`;
    }
    return escaped;
  });
}

/** A relative URL path the emitted script may navigate to or assert: '' or '/...'. */
function sameOriginPath(path: string, baseUrl: string): string {
  if (path === '') return baseUrl;
  if (
    !path.startsWith('/') ||
    path.startsWith('//') ||
    path.includes('\\') ||
    /[\p{Cc}\p{Zl}\p{Zp}]/u.test(path)
  ) {
    throw offOrigin('a step URL must be an absolute path within the environment base URL');
  }
  return new URL(path, baseUrl).href;
}

/** Refuses CSS selectors that reach beyond a plain selector (XPath, chains, positional). */
function cssSelector(value: string): string {
  const trimmed = value.trim();
  if (
    trimmed.length === 0 ||
    trimmed !== value ||
    value.includes('>>') ||
    value.startsWith('/') ||
    value.includes('//') ||
    value.includes('\\') ||
    enginePrefix.test(value) ||
    positionalCss.test(value)
  ) {
    throw policy('a CSS locator selector is outside the locator policy');
  }
  return value;
}

function locatorExpression(target: Locator): string {
  if (target.strategy === 'role') {
    if (!rolePattern.test(target.value) || target.name.length === 0) {
      throw policy('a role locator must carry a role and an accessible name');
    }
    return `page.getByRole(${literal(target.value)}, { name: ${literal(target.name)}, exact: true })`;
  }
  if (target.value.length === 0) {
    throw policy('a locator value must not be empty');
  }
  switch (target.strategy) {
    case 'label':
      return `page.getByLabel(${literal(target.value)}, { exact: true })`;
    case 'testid':
      return `page.getByTestId(${literal(target.value)})`;
    case 'text':
      return `page.getByText(${literal(target.value)}, { exact: true })`;
    case 'css':
      return `page.locator(${literal(cssSelector(target.value))})`;
  }
}

function operationLine(operation: Operation, baseUrl: string): string {
  switch (operation.op) {
    case 'goto':
      return `await page.goto(${literal(sameOriginPath(operation.path, baseUrl))});`;
    case 'expectUrl':
      return `await expect(page).toHaveURL(${literal(sameOriginPath(operation.path, baseUrl))});`;
    case 'click':
    case 'check':
    case 'uncheck':
    case 'hover':
      return `await ${locatorExpression(operation.target)}.${operation.op}();`;
    case 'fill':
      return `await ${locatorExpression(operation.target)}.fill(${literal(operation.value)});`;
    case 'select':
      return `await ${locatorExpression(operation.target)}.selectOption(${literal(operation.value)});`;
    case 'expectVisible':
      return `await expect(${locatorExpression(operation.target)}).toBeVisible();`;
    case 'expectHidden':
      return `await expect(${locatorExpression(operation.target)}).toBeHidden();`;
    case 'expectValue':
      return `await expect(${locatorExpression(operation.target)}).toHaveValue(${literal(operation.value)});`;
  }
}

/** The lines of one step's body: its operations, or a throw naming the reason code only. */
function stepLines(step: BoundStep, baseUrl: string, indent: string): string[] {
  if (step.state === 'bound') {
    return step.operations.map((operation) => `${indent}${operationLine(operation, baseUrl)}`);
  }
  const reason = step.reason;
  const allowed = step.state === 'unbound' ? unboundReasons : notApplicableReasons;
  if (reason === undefined || allowed[reason] !== true) {
    throw malformed('a step carried an invalid binding state or reason');
  }
  if (step.state === 'not_applicable') {
    return step.operations.map((operation) => `${indent}${operationLine(operation, baseUrl)}`);
  }
  // An unbound step fails at its own position with only the step number and closed reason;
  // no skip/soft assertion, so later steps do not run and an incomplete script is RED.
  const message = `evidgate: step ${step.no} is unbound (${reason})`;
  return [`${indent}throw new Error(${literal(message)});`];
}

export function emitScriptBody(input: EmitInput): string {
  if (input.baseUrl.length === 0) {
    throw malformed('the environment base URL is empty');
  }
  const lines: string[] = [importLine, '', `test.use({ baseURL: ${literal(input.baseUrl)} });`, ''];
  const details =
    input.testCaseId === undefined
      ? ''
      : `{ annotation: { type: "evidgate.id", description: ${literal(input.testCaseId)} } }, `;
  lines.push(`test(${literal(input.title)}, ${details}async ({ page }) => {`);
  // Exploration opens the base URL before step 1, so a spec starting with a click must too;
  // a leading goto of the base URL already does it and is not repeated.
  const first = input.steps[0];
  const opensBase =
    first?.state === 'bound' &&
    first.operations[0]?.op === 'goto' &&
    first.operations[0].path === '';
  if (!opensBase) lines.push(`  await page.goto(${literal(input.baseUrl)});`);
  for (const step of input.steps) {
    lines.push(`  await test.step(${literal(step.title)}, async () => {`);
    lines.push(...stepLines(step, input.baseUrl, '    '));
    lines.push('  });');
  }
  lines.push('});');
  return `${lines.join('\n')}\n`;
}
