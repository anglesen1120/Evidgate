// The parts of a script the lint has accepted, by place: what a repair may change (a locator
// call) kept apart from everything it may not. Reading a script the lint refused is a bug.
import ts from 'typescript';

import { Reader } from './grammarShapes.js';

import type { ScriptLocator } from './scriptText.js';

export interface LocatorSite {
  readonly locator: ScriptLocator;
  /** Offsets of the whole `page.getBy…(…)` call in the source text. */
  readonly start: number;
  readonly end: number;
}

/** One statement of a step. Every string member is raw source text, quotes included. */
export interface ModelStatement {
  /** The method or matcher name, or `throw` for an unbound step. */
  readonly op: string;
  readonly target?: LocatorSite;
  /** The filled, selected or expected value. */
  readonly value?: string;
  /** The URL of a `goto` or `toHaveURL`. */
  readonly url?: string;
  /** The message an unbound step throws. */
  readonly message?: string;
}

export interface ModelStep {
  readonly title: string;
  readonly statements: readonly ModelStatement[];
}

export interface ScriptModel {
  /** The id comment line, or ''. */
  readonly header: string;
  readonly baseUrl: string;
  readonly title: string;
  /** The test details object, or ''. */
  readonly annotation: string;
  /** The URL opened before the first step, or ''. */
  readonly openingUrl: string;
  /** Index 0 is step 1. */
  readonly steps: readonly ModelStep[];
}

function unreadable(): Error {
  return new Error('the script is not in the accepted shape');
}

function required<T>(value: T | undefined): T {
  if (value === undefined) throw unreadable();
  return value;
}

function site(node: ts.Expression, reader: Reader): LocatorSite {
  return {
    locator: required(reader.scriptLocator(node)),
    start: node.getStart(reader.source),
    end: node.end,
  };
}

function optionalRaw(node: ts.Node | undefined, reader: Reader): string {
  return node === undefined ? '' : reader.raw(node);
}

function statementOf(statement: ts.Statement, reader: Reader): ModelStatement {
  if (ts.isThrowStatement(statement)) {
    return { op: 'throw', message: reader.raw(statement.expression) };
  }
  const call = required(reader.awaited(statement));
  const op = call.method;
  const argument = call.args[0];
  if (reader.isIdent(call.target, 'page')) return { op, url: optionalRaw(argument, reader) };
  const subject = reader.plainCall(call.target, 'expect')?.[0];
  if (subject !== undefined && reader.isIdent(subject, 'page')) {
    return { op, url: optionalRaw(argument, reader) };
  }
  const target = site(subject ?? call.target, reader);
  return argument === undefined ? { op, target } : { op, target, value: reader.raw(argument) };
}

function stepOf(statement: ts.Statement, reader: Reader): ModelStep {
  const [title, callback] = required(reader.awaited(statement)).args;
  const body = required(reader.asyncArrow(callback, false));
  return {
    title: reader.raw(required(title)),
    statements: body.statements.map((inner) => statementOf(inner, reader)),
  };
}

export function readScriptModel(source: ts.SourceFile): ScriptModel {
  const reader = new Reader(source);
  const [, use, test] = source.statements;
  if (use === undefined || test === undefined) throw unreadable();
  if (!ts.isExpressionStatement(use) || !ts.isExpressionStatement(test)) throw unreadable();
  const options = required(reader.methodCall(use.expression)).args[0];
  const baseUrl = required(reader.objectValues(options, ['baseURL']))[0];
  const args = required(reader.plainCall(test.expression, 'test'));
  const body = required(reader.asyncArrow(args[args.length - 1], true));
  const [first] = body.statements;
  const call = first === undefined ? undefined : reader.awaited(first);
  const opens = call?.method === 'goto' && reader.isIdent(call.target, 'page');
  // Only a comment can stand before the import, and the lint allows just the id header there.
  const importStart = required(source.statements[0]).getStart(source);
  return {
    header: source.text.slice(0, importStart).trimEnd(),
    baseUrl: reader.raw(required(baseUrl)),
    title: reader.raw(required(args[0])),
    annotation: args.length === 3 ? optionalRaw(args[1], reader) : '',
    openingUrl: opens ? optionalRaw(call.args[0], reader) : '',
    steps: body.statements.slice(opens ? 1 : 0).map((statement) => stepOf(statement, reader)),
  };
}
