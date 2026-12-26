// The rules about a script's strings, free of the TypeScript compiler so the emitter can apply
// them before it prints anything. The lint applies the same functions to what was printed.
import { createHash } from 'node:crypto';

import type { RuleId } from './rules.js';

export const ROLE_PATTERN = /^[a-z]+$/;

/** Reasons a step can be `unbound` in an emitted script. */
export const UNBOUND_REASONS = [
  'ambiguous_match',
  'no_candidate',
  'element_not_reached',
  'origin_refused',
  'model_unmapped',
  'pre_check_failed',
  'capture_unavailable',
] as const;

export type UnboundReason = (typeof UNBOUND_REASONS)[number];

const unboundMessagePattern = new RegExp(
  `^evidgate: step [1-9]\\d{0,8} is unbound \\((?:${UNBOUND_REASONS.join('|')})\\)$`,
);

export function unboundStepMessage(step: number, reason: UnboundReason): string {
  return `evidgate: step ${step} is unbound (${reason})`;
}

export function isUnboundStepMessage(message: string): boolean {
  return unboundMessagePattern.test(message);
}

const nthEngine = /(^|[\s>+~,])\*?nth\s*=/i;
const xpathEngine = /(^|[\s>+~,])\*?xpath\s*=/i;
const namedEngine = /(^|[\s>+~,])\*?(css|text|role|id|data-testid|internal:[\w-]+)\s*=/i;
/** Playwright reads any `name=` head as a selector engine, and a leading quote as text. */
const engineHead = /^\s*(["']|[a-z0-9_+:*-]+\s*=)/i;
const positionalPseudo =
  /:(nth-|first|last|eq\(|lt\(|gt\(|right-of\(|left-of\(|above\(|below\(|near\()/i;
/**
 * `a + b` and `a ~ b` pick by place among siblings; quotes and brackets may hold either sign.
 * A selector whose brackets or quotes this cannot follow counts too: a browser may still read a
 * combinator in it. One pass: a regex over unclosed brackets rescans the rest from each of them.
 */
function mayPickBySibling(selector: string): boolean {
  let quote: string | undefined;
  let inBrackets = false;
  for (const char of selector) {
    if (quote !== undefined) {
      if (char === quote) quote = undefined;
    } else if (char === '"' || char === "'") {
      quote = char;
    } else if (inBrackets) {
      if (char === '[' || char === '(' || char === ')') return true;
      inBrackets = char !== ']';
    } else if (char === '[') {
      inBrackets = true;
    } else if (char === '+' || char === '~') {
      return true;
    }
  }
  return inBrackets || quote !== undefined;
}

/**
 * Why a CSS selector is outside the locator policy, or `undefined` when it is inside. An
 * escape or a comment can spell a positional pseudo-class unseen, so both count as one.
 */
export function cssRefusal(selector: string): RuleId | undefined {
  if (selector.length === 0 || selector.trim() !== selector) return 'locator_preference_order';
  if (nthEngine.test(selector)) return 'locator_nth';
  if (selector.includes('>>')) return 'locator_chain';
  if (
    selector.startsWith('/') ||
    selector.startsWith('..') ||
    selector.includes('//') ||
    xpathEngine.test(selector)
  ) {
    return 'locator_xpath';
  }
  if (engineHead.test(selector) || namedEngine.test(selector)) return 'locator_engine';
  if (
    selector.includes('\\') ||
    selector.includes('/*') ||
    positionalPseudo.test(selector) ||
    mayPickBySibling(selector)
  ) {
    return 'locator_positional_css';
  }
  return undefined;
}

export type ScriptLocator =
  | { readonly strategy: 'role'; readonly value: string; readonly name: string }
  | { readonly strategy: 'label' | 'testid' | 'text' | 'css'; readonly value: string };

/** Why a locator is outside the policy, or `undefined` when it is inside. */
export function locatorRefusal(locator: ScriptLocator): RuleId | undefined {
  if (locator.strategy === 'role') {
    return ROLE_PATTERN.test(locator.value) && locator.name.length > 0
      ? undefined
      : 'locator_preference_order';
  }
  if (locator.value.length === 0) return 'locator_preference_order';
  return locator.strategy === 'css' ? cssRefusal(locator.value) : undefined;
}

const unicodeEscape = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/gu;

/**
 * A JavaScript string literal for an untrusted value. `JSON.stringify` handles quotes,
 * backslashes, control characters and lone surrogates; the remaining invisible code points
 * (line/paragraph separators and format characters such as bidi controls) are escaped as
 * UTF-16 units too, so the literal is one line and reads in a diff as it executes.
 */
export function stringLiteral(value: string): string {
  return JSON.stringify(value).replace(unicodeEscape, (character) => {
    let escaped = '';
    for (let index = 0; index < character.length; index += 1) {
      escaped += `\\u${character.charCodeAt(index).toString(16).padStart(4, '0')}`;
    }
    return escaped;
  });
}

/** Whether the printed form of the strategy says `exact: true`; the others take no option. */
export function printsExact(strategy: ScriptLocator['strategy']): boolean {
  return strategy === 'role' || strategy === 'label' || strategy === 'text';
}

/** The one printed form of a locator. The caller has applied `locatorRefusal` first. */
export function locatorExpression(target: ScriptLocator): string {
  switch (target.strategy) {
    case 'role':
      return `page.getByRole(${stringLiteral(target.value)}, { name: ${stringLiteral(target.name)}, exact: true })`;
    case 'label':
      return `page.getByLabel(${stringLiteral(target.value)}, { exact: true })`;
    case 'testid':
      return `page.getByTestId(${stringLiteral(target.value)})`;
    case 'text':
      return `page.getByText(${stringLiteral(target.value)}, { exact: true })`;
    case 'css':
      return `page.locator(${stringLiteral(target.value)})`;
  }
}

/** `sha256:` plus the lowercase hex SHA-256 of the bytes (a string counts as UTF-8). */
export function contentHashOf(data: string | Uint8Array): string {
  return `sha256:${createHash('sha256').update(data).digest('hex')}`;
}
