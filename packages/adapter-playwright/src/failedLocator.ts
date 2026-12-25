// Derives `ext.failed_locator` from the error list of one attempt. Only a waiting line of the
// first real error's call log is read; the expression is a strict subset of Playwright's JS
// locator rendering, and everything else is carried whole as strategy `other`. Values are
// bounded and redacted like `error_summary`; anything unsafe omits the whole member.
import { redactUrls, stripAnsi } from './errorRedact.js';
import { FAILED_LOCATOR_ACTIONS, type FailedLocatorAction } from './failedLocatorActions.js';

export const FAILED_LOCATOR_VALUE_MAX = 512;
export const FAILED_LOCATOR_NAME_MAX = 256;

export type FailedLocatorStrategy =
  'role' | 'label' | 'testid' | 'text' | 'css' | 'xpath' | 'other';

export type FailedLocatorMatch = 'none' | 'one' | 'many';

/** The closed wire member, present only when the call log names one locator with certainty. */
export interface FailedLocator {
  strategy: FailedLocatorStrategy;
  value: string;
  name?: string;
  action?: FailedLocatorAction;
  match?: FailedLocatorMatch;
}

export interface FailedLocatorError {
  message?: string;
  value?: string;
}

const ACTION_SET: ReadonlySet<string> = new Set(FAILED_LOCATOR_ACTIONS);
const BARE_TIMEOUT = /^Test timeout of \d+ms exceeded\.$/;
const LINE_BREAK = /\r\n|[\n\r]/;
const ERROR_READ_MAX = 65_536;
const UNSAFE_CHARS = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u;
// A matcher that may be given a list; `toHaveCount` is asked about the count itself.
const LIST_CAPABLE_MATCHER = /\bexpect\([A-Za-z]+\)\.(?:not\.)?to(?!HaveCount\b)[A-Za-z]+\(/;
// `locator.waitFor` logs the awaited state after the expression.
const WAIT_STATE = / to be (?:visible|hidden|detached)$/;
const LONE_SURROGATE = /[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/;
const ROLE = /^[a-z]+$/;

function textOf(error: FailedLocatorError | undefined): string | undefined {
  const text: unknown = error?.message ?? error?.value;
  return typeof text === 'string' ? text : undefined;
}

/** The index of the error `ext.failed_locator` is read from: a bare test timeout says nothing. */
export function readErrorIndex(first: string, count: number): number {
  return count > 1 && BARE_TIMEOUT.test(stripAnsi(first).trim()) ? 1 : 0;
}

/** The action or matcher name on the error's first line, when it is in the closed set. */
function actionOf(firstLine: string): FailedLocatorAction | undefined {
  const locatorCall = /^(?:[A-Za-z]*Error:\s*)?(?:locator|frameLocator)\.([A-Za-z]+)\b/.exec(
    firstLine,
  );
  const matcherCall =
    /^Error: expect\((?:locator|page|frameLocator)\)\.(?:not\.)?([A-Za-z]+)\([^)]*\) failed/.exec(
      firstLine,
    );
  const name = locatorCall?.[1] ?? matcherCall?.[1];
  return name !== undefined && ACTION_SET.has(name) ? (name as FailedLocatorAction) : undefined;
}

/**
 * How many elements the call log says the locator resolved to: strict-mode text and
 * `locator resolved to N elements` give `many`; a resolved element line gives `one`; an
 * explicit not-found / zero, or a log that only ever waited, gives `none`. A list matcher
 * resolves several elements on purpose, so for it only strict mode says `many`; otherwise
 * the count is left out.
 */
function matchOf(
  lines: readonly string[],
  callLog: readonly string[],
  matcher: boolean,
): FailedLocatorMatch | undefined {
  const many = /\bresolved to (\d+) elements?\b/g;
  for (const line of lines) {
    const text = line.trim();
    if (
      !text.startsWith('Error:') &&
      !text.startsWith('- ') &&
      !/^\d+\s*×/.test(text) &&
      !text.includes('strict mode violation')
    ) {
      continue;
    }
    for (const found of text.matchAll(many)) {
      if (Number(found[1]) < 2) continue;
      const strict = lines.some((other) => /^\s*Error:.*strict mode violation/.test(other));
      return matcher && !strict ? undefined : 'many';
    }
  }
  if (/\bresolved to 1 element\b/.test(lines.join('\n'))) return 'one';
  for (const line of callLog) {
    if (/\blocator resolved to\b/.test(line) && !/\bresolved to \d+ elements?\b/.test(line)) {
      return 'one';
    }
  }
  for (const line of lines) {
    const text = line.trim();
    if (
      (text.startsWith('Error:') || text.startsWith('- ')) &&
      (/\belement\(s\) not found\b/.test(text) || /\bresolved to 0 elements?\b/.test(text))
    ) {
      return 'none';
    }
  }
  return 'none';
}

interface ParsedExpression {
  strategy: FailedLocatorStrategy;
  value: string;
  name?: string;
}

interface StringToken {
  value: string;
  next: number;
}

function skipWs(src: string, start: number): number {
  let i = start;
  while (i < src.length && (src[i] === ' ' || src[i] === '\t')) i++;
  return i;
}

function hexValue(text: string): number | undefined {
  return /^[0-9A-Fa-f]+$/.test(text) ? Number.parseInt(text, 16) : undefined;
}

function parseEscape(src: string, start: number): StringToken | undefined {
  const ch = src[start];
  if (ch === undefined) return undefined;
  const simple: Record<string, string> = {
    "'": "'",
    '"': '"',
    '\\': '\\',
    n: '\n',
    r: '\r',
    t: '\t',
    b: '\b',
    f: '\f',
    v: '\v',
  };
  const mapped = simple[ch];
  if (mapped !== undefined) return { value: mapped, next: start + 1 };
  if (ch === '0' && !/[0-9]/.test(src[start + 1] ?? '')) return { value: '\0', next: start + 1 };
  if (ch === 'x') {
    const value = hexValue(src.slice(start + 1, start + 3));
    return value === undefined ? undefined : { value: String.fromCharCode(value), next: start + 3 };
  }
  if (ch === 'u') {
    if (src[start + 1] === '{') {
      const close = src.indexOf('}', start + 2);
      if (close < 0) return undefined;
      const value = hexValue(src.slice(start + 2, close));
      if (value === undefined || value > 0x10ffff) return undefined;
      return { value: String.fromCodePoint(value), next: close + 1 };
    }
    const value = hexValue(src.slice(start + 1, start + 5));
    return value === undefined || value > 0xffff
      ? undefined
      : { value: String.fromCharCode(value), next: start + 5 };
  }
  return undefined;
}

function parseString(src: string, start: number): StringToken | undefined {
  const quote = src[start];
  if (quote !== "'" && quote !== '"') return undefined;
  let value = '';
  let i = start + 1;
  while (i < src.length) {
    const ch = src[i];
    if (ch === undefined) return undefined;
    if (ch === quote) return { value, next: i + 1 };
    if (ch === '\\') {
      const escaped = parseEscape(src, i + 1);
      if (escaped === undefined) return undefined;
      value += escaped.value;
      i = escaped.next;
      continue;
    }
    const code = ch.charCodeAt(0);
    if (code < 0x20 || code === 0x7f) return undefined;
    value += ch;
    i++;
  }
  return undefined;
}

interface RoleOptions {
  name?: string;
  exact?: boolean;
  next: number;
}

function parseRoleOptions(src: string, start: number): RoleOptions | undefined {
  if (src[start] !== '{') return undefined;
  const options: RoleOptions = { next: start };
  let i = skipWs(src, start + 1);
  if (src[i] === '}') return { ...options, next: i + 1 };
  const seen = new Set<string>();
  for (;;) {
    const keyMatch = /^(name|exact)\b/.exec(src.slice(i));
    if (keyMatch === null) return undefined;
    const key = keyMatch[1] ?? '';
    if (seen.has(key)) return undefined;
    seen.add(key);
    i = skipWs(src, i + key.length);
    if (src[i] !== ':') return undefined;
    i = skipWs(src, i + 1);
    if (key === 'name') {
      const token = parseString(src, i);
      if (token === undefined) return undefined;
      options.name = token.value;
      i = token.next;
    } else {
      const rest = src.slice(i);
      const flag = /^(true|false)\b/.exec(rest);
      if (flag === null) return undefined;
      options.exact = flag[1] === 'true';
      i += (flag[1] ?? '').length;
    }
    i = skipWs(src, i);
    if (src[i] === '}') return { ...options, next: i + 1 };
    if (src[i] !== ',') return undefined;
    i = skipWs(src, i + 1);
    if (src[i] === '}') return undefined;
  }
}

/** One parsed expression; a form outside the accepted subset becomes `other` with the text. */
function parseExpression(raw: string): ParsedExpression {
  const expr = raw.trim();
  const fallback: ParsedExpression = { strategy: 'other', value: expr };
  const fnMatch = /^(getBy[A-Za-z]+|locator|frameLocator)\(/.exec(expr);
  if (fnMatch === null) return fallback;
  const fn = fnMatch[1] ?? '';
  let i = skipWs(expr, fnMatch[0].length);
  const first = parseString(expr, i);
  if (first === undefined) return fallback;
  i = first.next;
  if (fn === 'getByRole') {
    i = skipWs(expr, i);
    let options: RoleOptions = { next: i };
    if (expr[i] === ',') {
      i = skipWs(expr, i + 1);
      const parsed = parseRoleOptions(expr, i);
      if (parsed === undefined) return fallback;
      options = parsed;
      i = options.next;
    }
    i = skipWs(expr, i);
    if (expr[i] !== ')' || skipWs(expr, i + 1) !== expr.length) return fallback;
    if (!ROLE.test(first.value)) return fallback;
    const result: ParsedExpression = { strategy: 'role', value: first.value };
    if (options.name !== undefined) result.name = options.name;
    return result;
  }
  if (fn !== 'getByLabel' && fn !== 'getByTestId' && fn !== 'getByText' && fn !== 'locator') {
    return fallback;
  }
  i = skipWs(expr, i);
  if (expr[i] !== ')' || skipWs(expr, i + 1) !== expr.length) return fallback;
  if (fn === 'locator') {
    const selector = first.value;
    const strategy: FailedLocatorStrategy = /^(?:xpath=|\/\/|\.\.|\(\s*\/\/)/i.test(selector)
      ? 'xpath'
      : 'css';
    return { strategy, value: selector };
  }
  return {
    strategy: fn === 'getByLabel' ? 'label' : fn === 'getByTestId' ? 'testid' : 'text',
    value: first.value,
  };
}

function cleanText(raw: string, max: number): string | undefined {
  const stripped = stripAnsi(raw);
  // The URL pattern backtracks badly on long dotted text: refuse it before matching.
  if (stripped.length === 0 || stripped.length > max * 8) return undefined;
  if (UNSAFE_CHARS.test(stripped) || LONE_SURROGATE.test(stripped)) return undefined;
  const redacted = redactUrls(stripped);
  if (redacted.length === 0 || redacted.length > max) return undefined;
  return redacted;
}

/**
 * The `ext.failed_locator` of one attempt, or `undefined` when the first real error has no
 * single waiting locator, or the derived value is unsafe or over its cap.
 */
export function failedLocator(
  errors: readonly FailedLocatorError[] | undefined,
): FailedLocator | undefined {
  if (errors === undefined || errors.length === 0) return undefined;
  const first = textOf(errors[0]);
  if (first === undefined) return undefined;
  const chosen = textOf(errors[readErrorIndex(first, errors.length)]);
  if (chosen === undefined) return undefined;

  const cleaned = stripAnsi(chosen.slice(0, ERROR_READ_MAX));
  const lines = cleaned.split(LINE_BREAK);
  const firstLine = lines.find((line) => line.trim().length > 0)?.trim() ?? '';
  const logStart = lines.findIndex((line) => line.trim() === 'Call log:');
  if (logStart < 0) return undefined;
  const callLog: string[] = [];
  for (let i = logStart + 1; i < lines.length; i++) {
    const line = lines[i] ?? '';
    if (line.trim().length === 0 || /^\s*\d+\s*\|/.test(line)) break;
    callLog.push(line);
  }

  const action = actionOf(firstLine);
  const waiting = new Set<string>();
  for (const line of callLog) {
    const found = /^\s*-\s+waiting for\s+(.+)$/.exec(line);
    if (found === null) continue;
    let expression = (found[1] ?? '').trim();
    if (action === 'waitFor') expression = expression.replace(WAIT_STATE, '');
    if (!/^(?:getBy[A-Za-z]*\(|locator\(|frameLocator\()/.test(expression)) continue;
    waiting.add(expression);
  }
  if (waiting.size !== 1) return undefined;
  const expression = [...waiting][0];
  if (expression === undefined) return undefined;

  const parsed = parseExpression(expression);
  const value = cleanText(parsed.value, FAILED_LOCATOR_VALUE_MAX);
  if (value === undefined) return undefined;
  const member: FailedLocator = { strategy: parsed.strategy, value };
  if (parsed.name !== undefined) {
    const name = cleanText(parsed.name, FAILED_LOCATOR_NAME_MAX);
    if (name === undefined) return undefined;
    member.name = name;
  }
  if (action !== undefined) member.action = action;
  // `toHaveCount` expects several elements too, but its count is what the caller asked about.
  // Read from every line, not the action: a custom expect message takes the first line.
  const listMatcher = lines.slice(0, logStart).some((line) => LIST_CAPABLE_MATCHER.test(line));
  const match = matchOf(lines, callLog, listMatcher);
  if (match !== undefined) member.match = match;
  return member;
}
