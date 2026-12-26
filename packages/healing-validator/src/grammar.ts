// The closed grammar of a generated Playwright spec: an allowlist that accepts exactly what the
// emitter prints and refuses every other node shape. Untrusted text is judged as data only,
// and the walk follows the emitter's own layout, so its depth is bounded by the grammar.
import ts from 'typescript';

import { Sink, httpOrigin, Reader } from './grammarShapes.js';
import { commentViolations } from './grammarComments.js';
import { isUnboundStepMessage } from './scriptText.js';

import type { MethodCall, Refusal } from './grammarShapes.js';
import type { Violation } from './types.js';

const MODULE = "'@playwright/test'";
const IMPORT_NAMES = ['expect', 'test'] as const;
const ANNOTATION_TYPE = 'evidgate.id';
const NO_ARG_OPERATIONS: ReadonlySet<string> = new Set(['click', 'check', 'uncheck', 'hover']);
const VALUE_OPERATIONS: ReadonlySet<string> = new Set(['fill', 'selectOption']);
export const MATCHERS: Readonly<Record<string, 'url' | 'locator-none' | 'locator-value'>> = {
  toHaveURL: 'url',
  toBeVisible: 'locator-none',
  toBeHidden: 'locator-none',
  toHaveValue: 'locator-value',
};

/** The whole file: exactly the three emitted top statements, then every step body in order. */
export function grammarViolations(source: ts.SourceFile): readonly Violation[] {
  const sink = new Sink();
  const reader = new Reader(source);
  const steps: ts.Block[] = [];
  checkTop(source, reader, sink, steps);
  for (const body of steps) {
    if (!sink.full) checkStepBody(body, reader, sink);
  }
  commentViolations(source, sink);
  return [...sink.items].sort((left, right) => left.position - right.position);
}

function checkTop(source: ts.SourceFile, reader: Reader, sink: Sink, steps: ts.Block[]): void {
  const eof = (): Violation => ({ rule_id: 'closed_grammar', position: source.getEnd() });
  const [first, second, third, extra] = source.statements;
  if (first === undefined) return sink.add(eof());
  sink.add(importMatches(first, reader));
  if (second === undefined) return sink.add(eof());
  sink.add(baseUrlMatches(second, reader));
  if (third === undefined) return sink.add(eof());
  if (extra !== undefined) sink.add(reader.refuse(extra));
  const test = testMatches(third, reader);
  if ('rule_id' in test) return sink.add(test);
  checkTestBody(test.body, reader, sink, steps);
}

function importMatches(statement: ts.Statement, reader: Reader): Refusal {
  if (!ts.isImportDeclaration(statement)) return reader.refuse(statement);
  if (statement.modifiers !== undefined || statement.attributes !== undefined) {
    return reader.refuse(statement);
  }
  const specifier = statement.moduleSpecifier;
  if (!ts.isStringLiteral(specifier) || reader.raw(specifier) !== MODULE) {
    return reader.refuse(specifier);
  }
  const clause = statement.importClause;
  const bindings = clause?.namedBindings;
  if (
    clause === undefined ||
    clause.phaseModifier !== undefined ||
    clause.name !== undefined ||
    bindings === undefined ||
    !ts.isNamedImports(bindings) ||
    bindings.elements.length !== IMPORT_NAMES.length
  ) {
    return reader.refuse(statement);
  }
  for (const [index, name] of IMPORT_NAMES.entries()) {
    const element = bindings.elements[index];
    if (
      element === undefined ||
      element.isTypeOnly ||
      element.propertyName !== undefined ||
      !reader.isIdent(element.name, name)
    ) {
      return reader.refuse(statement);
    }
  }
  return undefined;
}

function baseUrlMatches(statement: ts.Statement, reader: Reader): Refusal {
  const call = ts.isExpressionStatement(statement)
    ? reader.methodCall(statement.expression)
    : undefined;
  if (call === undefined || call.method !== 'use' || !reader.isIdent(call.target, 'test')) {
    return reader.refuse(statement);
  }
  const values =
    call.args.length === 1 ? reader.objectValues(call.args[0], ['baseURL']) : undefined;
  const value = values?.[0];
  if (value === undefined || !ts.isStringLiteral(value)) return reader.refuse(value ?? statement);
  const text = value.text;
  const origin = httpOrigin(text);
  if (origin === undefined) return reader.refuse(value);
  reader.baseOrigin = origin;
  return undefined;
}

interface TestParts {
  readonly body: ts.Block;
}

function testMatches(statement: ts.Statement, reader: Reader): Violation | TestParts {
  const call = ts.isExpressionStatement(statement)
    ? reader.plainCall(statement.expression, 'test')
    : undefined;
  if (call === undefined || call.length < 2 || call.length > 3) {
    return reader.refuse(statement);
  }
  const title = call[0];
  if (reader.str(title) === undefined) return reader.refuse(title ?? statement);
  const details = call.length === 3 ? call[1] : undefined;
  const refused = details === undefined ? undefined : annotationMatches(details, reader);
  if (refused !== undefined) return refused;
  const callback = call[call.length - 1];
  const body = reader.asyncArrow(callback, true);
  return body === undefined ? reader.refuse(callback ?? statement) : { body };
}

function annotationMatches(node: ts.Node, reader: Reader): Refusal {
  const outer = reader.objectValues(node, ['annotation']);
  const inner =
    outer === undefined ? undefined : reader.objectValues(outer[0], ['type', 'description']);
  if (outer === undefined || inner === undefined) return reader.refuse(outer?.[0] ?? node);
  const [type, description] = inner;
  const valid = reader.str(type) === ANNOTATION_TYPE && reader.str(description) !== undefined;
  return valid ? undefined : reader.refuse(type ?? outer[0] ?? node);
}

function checkTestBody(body: ts.Block, reader: Reader, sink: Sink, steps: ts.Block[]): void {
  let opened = false;
  const refusedBefore = sink.items.length;
  for (const [index, statement] of body.statements.entries()) {
    if (sink.full) return;
    const call = reader.awaited(statement);
    const opening = index === 0 && reader.isIdent(call?.target, 'page') && call?.method === 'goto';
    if (opening && call !== undefined) {
      opened = true;
      sink.add(gotoMatches(call, statement, reader));
      continue;
    }
    const step = stepMatches(statement, reader);
    if ('rule_id' in step) sink.add(step);
    else steps.push(step);
  }
  // An empty step is legal (the emitter prints one); a test that neither opens nor acts is not.
  const idle = !opened && steps.every((block) => block.statements.length === 0);
  if (idle && sink.items.length === refusedBefore) sink.add(reader.refuse(body));
}

function gotoMatches(call: MethodCall, statement: ts.Statement, reader: Reader): Refusal {
  if (call.method !== 'goto') return reader.refuse(statement);
  if (call.args.length !== 1) return reader.refuse(statement);
  return reader.sameOriginUrl(call.args[0]);
}

function stepMatches(statement: ts.Statement, reader: Reader): Violation | ts.Block {
  const call = reader.awaited(statement);
  if (call === undefined || call.method !== 'step' || !reader.isIdent(call.target, 'test')) {
    return reader.refuse(statement);
  }
  if (call.args.length !== 2 || reader.str(call.args[0]) === undefined) {
    return reader.refuse(statement);
  }
  const body = reader.asyncArrow(call.args[1], false);
  return body ?? reader.refuse(call.args[1] ?? statement);
}

function checkStepBody(body: ts.Block, reader: Reader, sink: Sink): void {
  const [first, ...rest] = body.statements;
  if (first === undefined) return;
  if (ts.isThrowStatement(first)) {
    sink.add(throwMatches(first, reader));
    for (const statement of rest) {
      if (sink.full) return;
      sink.add(reader.refuse(statement));
    }
    return;
  }
  for (const statement of body.statements) {
    if (sink.full) return;
    sink.add(operationMatches(statement, reader));
  }
}

function throwMatches(statement: ts.ThrowStatement, reader: Reader): Refusal {
  const made = statement.expression;
  if (
    !ts.isNewExpression(made) ||
    made.typeArguments !== undefined ||
    !reader.isIdent(made.expression, 'Error')
  ) {
    return reader.refuse(made);
  }
  const args = made.arguments;
  const message = args?.length === 1 ? reader.str(args[0]) : undefined;
  if (args?.length !== 1 || message === undefined) return reader.refuse(args?.[0] ?? made);
  return isUnboundStepMessage(message) ? undefined : reader.refuse(args[0] ?? made);
}

function operationMatches(statement: ts.Statement, reader: Reader): Refusal {
  const call = reader.awaited(statement);
  if (call === undefined) return reader.refuse(statement);
  if (reader.isIdent(call.target, 'page')) return gotoMatches(call, statement, reader);
  const expectArgs = reader.plainCall(call.target, 'expect');
  if (expectArgs !== undefined) return expectMatches(call, expectArgs, statement, reader);
  const locator = reader.locator(call.target);
  if (locator !== undefined) return locator;
  return locatorOperation(call, statement, reader);
}

function expectMatches(
  call: MethodCall,
  expectArgs: ts.NodeArray<ts.Expression>,
  statement: ts.Statement,
  reader: Reader,
): Refusal {
  const mode = Object.hasOwn(MATCHERS, call.method) ? MATCHERS[call.method] : undefined;
  const subject = expectArgs[0];
  if (mode === undefined || expectArgs.length !== 1 || subject === undefined) {
    return reader.refuse(statement);
  }
  if (mode === 'url') {
    if (!reader.isIdent(subject, 'page')) return reader.refuse(subject);
    if (call.args.length !== 1) return reader.refuse(statement);
    return reader.sameOriginUrl(call.args[0]);
  }
  const locator = reader.locator(subject);
  if (locator !== undefined) return locator;
  if (mode === 'locator-none') {
    return call.args.length === 0 ? undefined : reader.refuse(call.args[0] ?? statement);
  }
  if (call.args.length !== 1) return reader.refuse(statement);
  const value = call.args[0];
  return reader.str(value) === undefined ? reader.refuse(value ?? statement) : undefined;
}

function locatorOperation(call: MethodCall, statement: ts.Statement, reader: Reader): Refusal {
  if (NO_ARG_OPERATIONS.has(call.method)) {
    return call.args.length === 0 ? undefined : reader.refuse(call.args[0] ?? statement);
  }
  if (!VALUE_OPERATIONS.has(call.method) || call.args.length !== 1) {
    return reader.refuse(statement);
  }
  const value = call.args[0];
  return reader.str(value) === undefined ? reader.refuse(value ?? statement) : undefined;
}
