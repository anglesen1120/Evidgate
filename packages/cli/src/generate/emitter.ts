// Emits one deterministic Playwright spec body from bound steps. Untrusted text (case title,
// step text, accessible names, locator values, URLs) reaches the file only through a JSON
// string literal, so it can never become code, a comment or a second statement; the output
// carries no timestamp, random value or environment-dependent ordering.
import {
  locatorRefusal,
  UNBOUND_REASONS,
  unboundStepMessage,
  type UnboundReason,
} from '@evidgate/healing-validator/script-text';

import { CliError } from '../errors.js';

import type { BoundStep, Locator, Operation, StepReason } from './types.js';

const importLine = "import { expect, test } from '@playwright/test';";

/** Reasons a step can be `not_applicable`; any other reason on that state is malformed. */
const notApplicableReasons: Readonly<Partial<Record<StepReason, true>>> = {
  navigation_only: true,
  data_setup: true,
  assertion_on_absence: true,
};

const unicodeEscape = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/gu;

export interface EmitInput {
  readonly title: string;
  /** The linked case's annotation id, or `undefined` when the case has no single live link. */
  readonly annotationId?: string | undefined;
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

function refusalMessage(target: Locator): string {
  if (target.strategy === 'role') return 'a role locator must carry a role and an accessible name';
  if (target.value.length === 0) return 'a locator value must not be empty';
  return 'a CSS locator selector is outside the locator policy';
}

function locatorExpression(target: Locator): string {
  // The same rule the lint applies to the printed text, so a refusal happens before printing.
  if (locatorRefusal(target) !== undefined) {
    throw policy(refusalMessage(target));
  }
  switch (target.strategy) {
    case 'role':
      return `page.getByRole(${literal(target.value)}, { name: ${literal(target.name)}, exact: true })`;
    case 'label':
      return `page.getByLabel(${literal(target.value)}, { exact: true })`;
    case 'testid':
      return `page.getByTestId(${literal(target.value)})`;
    case 'text':
      return `page.getByText(${literal(target.value)}, { exact: true })`;
    case 'css':
      return `page.locator(${literal(target.value)})`;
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

function isUnboundReason(reason: StepReason): reason is UnboundReason {
  return (UNBOUND_REASONS as readonly StepReason[]).includes(reason);
}

/** The lines of one step's body: its operations, or a throw naming the reason code only. */
function stepLines(step: BoundStep, baseUrl: string, indent: string): string[] {
  if (step.state === 'bound') {
    return step.operations.map((operation) => `${indent}${operationLine(operation, baseUrl)}`);
  }
  const reason = step.reason;
  if (step.state === 'not_applicable') {
    if (reason === undefined || notApplicableReasons[reason] !== true) {
      throw malformed('a step carried an invalid binding state or reason');
    }
    return step.operations.map((operation) => `${indent}${operationLine(operation, baseUrl)}`);
  }
  if (reason === undefined || !isUnboundReason(reason)) {
    throw malformed('a step carried an invalid binding state or reason');
  }
  // An unbound step fails at its own position with only the step number and closed reason;
  // no skip/soft assertion, so later steps do not run and an incomplete script is RED.
  return [`${indent}throw new Error(${literal(unboundStepMessage(step.no, reason))});`];
}

export function emitScriptBody(input: EmitInput): string {
  if (input.baseUrl.length === 0) {
    throw malformed('the environment base URL is empty');
  }
  const lines: string[] = [importLine, '', `test.use({ baseURL: ${literal(input.baseUrl)} });`, ''];
  const details =
    input.annotationId === undefined
      ? ''
      : `{ annotation: { type: "evidgate.id", description: ${literal(input.annotationId)} } }, `;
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
