// Every place two accepted scripts differ. A locator call is the one part a repair may change,
// so those are kept with their baseline place; the text check then proves nothing else moved.
import ts from 'typescript';

import { isAssertionOp, matcherClass } from './locatorChange.js';
import { locatorExpression } from './scriptText.js';

import type { LocatorChange } from './locatorChange.js';
import type { LocatorSite, ModelStatement, ModelStep, ScriptModel } from './scriptModel.js';
import type { AstChange, ChangeKind } from './types.js';

export interface ScriptDiff {
  /** In script order, uncapped. */
  readonly changes: readonly AstChange[];
  readonly locators: readonly LocatorChange[];
  /** A filled, selected or expected value is not the one the baseline has. */
  readonly dataChanged: boolean;
  /** Every statement was compared with its counterpart. */
  readonly complete: boolean;
}

interface Collected {
  readonly changes: AstChange[];
  readonly locators: LocatorChange[];
  dataChanged: boolean;
  complete: boolean;
}

interface Place {
  readonly step: number;
  readonly position: number;
}

/** A raw piece of source as its tokens, so quoting, spacing and comments do not count. */
function meaningOf(raw: string | undefined): string {
  if (raw === undefined) return '';
  const scanner = ts.createScanner(ts.ScriptTarget.Latest, true, ts.LanguageVariant.Standard, raw);
  const tokens: string[] = [];
  for (let kind = scanner.scan(); kind !== ts.SyntaxKind.EndOfFileToken; kind = scanner.scan()) {
    tokens.push(
      kind === ts.SyntaxKind.StringLiteral
        ? JSON.stringify(scanner.getTokenValue())
        : scanner.getTokenText(),
    );
  }
  return tokens.join(' ');
}

function differs(left: string | undefined, right: string | undefined): boolean {
  return left !== right && meaningOf(left) !== meaningOf(right);
}

function targetChange(
  before: ModelStatement,
  after: ModelStatement,
  old: LocatorSite,
  next: LocatorSite,
  place: Place,
  found: Collected,
): void {
  if (locatorExpression(old.locator) === locatorExpression(next.locator)) return;
  const assertion =
    before.op === after.op && isAssertionOp(before.op) ? matcherClass(before.op) : undefined;
  const kind = assertion === 'presence' ? 'assertion_subject_changed' : 'locator';
  found.changes.push({ kind, ...place });
  found.locators.push({
    old,
    next: next.locator,
    ...(assertion === undefined ? {} : { assertion }),
  });
}

function diffStatement(
  before: ModelStatement,
  after: ModelStatement,
  place: Place,
  found: Collected,
): void {
  const add = (kind: ChangeKind): void => void found.changes.push({ kind, ...place });
  if (before.op !== after.op) {
    add('operation');
    found.complete = false;
  }
  if (before.target !== undefined && after.target !== undefined) {
    targetChange(before, after, before.target, after.target, place, found);
  }
  if (differs(before.value, after.value)) {
    add('value');
    found.dataChanged = true;
  }
  if (differs(before.url, after.url)) {
    add('url');
    if (before.op === 'toHaveURL' || after.op === 'toHaveURL') found.dataChanged = true;
  }
  if (differs(before.message, after.message)) add('unbound_message');
}

function diffSteps(
  before: readonly ModelStep[],
  after: readonly ModelStep[],
  found: Collected,
): void {
  if (before.length !== after.length) {
    found.changes.push({ kind: 'steps' });
    found.complete = false;
    return;
  }
  for (const [index, left] of before.entries()) {
    const right = after[index];
    if (right === undefined) continue;
    const step = index + 1;
    const renamed = differs(left.title, right.title);
    const resized = left.statements.length !== right.statements.length;
    if (renamed) found.changes.push({ kind: 'step_title', step });
    if (resized) found.changes.push({ kind: 'statements', step });
    if (renamed || resized) {
      found.complete = false;
      continue;
    }
    for (const [at, statement] of left.statements.entries()) {
      const other = right.statements[at];
      if (other !== undefined) diffStatement(statement, other, { step, position: at + 1 }, found);
    }
  }
}

export function diffScripts(before: ScriptModel, after: ScriptModel): ScriptDiff {
  const found: Collected = { changes: [], locators: [], dataChanged: false, complete: true };
  if (before.header !== after.header) found.changes.push({ kind: 'header' });
  if (differs(before.baseUrl, after.baseUrl)) found.changes.push({ kind: 'base_url' });
  if (differs(before.title, after.title)) found.changes.push({ kind: 'test_title' });
  if (differs(before.annotation, after.annotation)) found.changes.push({ kind: 'annotation' });
  if (differs(before.openingUrl, after.openingUrl)) found.changes.push({ kind: 'opening_url' });
  diffSteps(before.steps, after.steps, found);
  return found;
}

/**
 * Whether the patched text is the baseline with only the changed locator calls printed anew.
 * Anything else the parts above do not hold (spacing, comments, quoting) makes it false.
 */
export function onlyLocatorsRewritten(
  baseline: string,
  patched: string,
  locators: readonly LocatorChange[],
): boolean {
  const parts: string[] = [];
  let at = 0;
  for (const { old, next } of locators) {
    parts.push(baseline.slice(at, old.start), locatorExpression(next));
    at = old.end;
  }
  parts.push(baseline.slice(at));
  return parts.join('') === patched;
}
