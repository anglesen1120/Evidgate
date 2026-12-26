// The small node readers of the closed grammar. Each answers "is this node exactly the shape
// the emitter prints" and nothing wider: names are compared on their raw source text (so an
// escaped identifier or a quoted key is a different name), a string is a plain string literal,
// and a check that fails returns the place to report instead of looking further down.
import ts from 'typescript';

import { MAX_FINDINGS, type RuleId } from './rules.js';
import { locatorRefusal } from './scriptText.js';

import type { ScriptLocator } from './scriptText.js';
import type { Violation } from './types.js';

export class Sink {
  readonly items: Violation[] = [];

  get full(): boolean {
    return this.items.length >= MAX_FINDINGS;
  }

  add(violation: Violation | undefined): void {
    if (violation !== undefined && !this.full) this.items.push(violation);
  }
}

export interface MethodCall {
  readonly target: ts.Expression;
  readonly method: string;
  readonly args: ts.NodeArray<ts.Expression>;
}

/** A unit the grammar leaves as-is is `undefined`; a refused one is where to point. */
export type Refusal = Violation | undefined;

type LocatorSpec = (args: ts.NodeArray<ts.Expression>, reader: Reader) => ScriptLocator | undefined;

const unsafeUrlCharacter = /[\p{Cc}\p{Cf}\p{Z}\\]/u;

/**
 * The origin of an http(s) URL without credentials. The URL parser trims and rewrites its
 * input, so any space, control, format or backslash character is refused before it runs.
 */
export function httpOrigin(text: string): string | undefined {
  if (unsafeUrlCharacter.test(text)) return undefined;
  let url: URL;
  try {
    url = new URL(text);
  } catch {
    return undefined;
  }
  const web = url.protocol === 'http:' || url.protocol === 'https:';
  return web && url.username === '' && url.password === '' ? url.origin : undefined;
}

/** A member a node type does not declare but the parser may still attach (error recovery). */
function carries(node: ts.Node, key: string): boolean {
  return Reflect.get(node, key) !== undefined;
}

export class Reader {
  /** Set by `test.use`; goto and toHaveURL are judged against it. */
  baseOrigin: string | undefined;

  constructor(readonly source: ts.SourceFile) {}

  refuse(node: ts.Node, rule: RuleId = 'closed_grammar'): Violation {
    return { rule_id: rule, position: node.getStart(this.source) };
  }

  raw(node: ts.Node): string {
    return node.getText(this.source);
  }

  isIdent(node: ts.Node | undefined, name: string): boolean {
    return node !== undefined && ts.isIdentifier(node) && this.raw(node) === name;
  }

  str(node: ts.Node | undefined): string | undefined {
    return node !== undefined && ts.isStringLiteral(node) ? node.text : undefined;
  }

  /** A call with no `?.` and no type arguments. */
  methodCall(node: ts.Node | undefined): MethodCall | undefined {
    if (node === undefined || !ts.isCallExpression(node)) return undefined;
    if (node.questionDotToken !== undefined || node.typeArguments !== undefined) return undefined;
    const callee = node.expression;
    if (!ts.isPropertyAccessExpression(callee) || callee.questionDotToken !== undefined) {
      return undefined;
    }
    if (!ts.isIdentifier(callee.name)) return undefined;
    return { target: callee.expression, method: this.raw(callee.name), args: node.arguments };
  }

  /** `await <call>;` as a whole statement, nothing around it. */
  awaited(statement: ts.Statement): MethodCall | undefined {
    if (!ts.isExpressionStatement(statement)) return undefined;
    const expression = statement.expression;
    return ts.isAwaitExpression(expression) ? this.methodCall(expression.expression) : undefined;
  }

  /** `name(<one argument>)`, a plain function call; returns the arguments. */
  plainCall(node: ts.Node | undefined, name: string): ts.NodeArray<ts.Expression> | undefined {
    if (node === undefined || !ts.isCallExpression(node)) return undefined;
    if (node.questionDotToken !== undefined || node.typeArguments !== undefined) return undefined;
    return this.isIdent(node.expression, name) ? node.arguments : undefined;
  }

  /** The values of an object literal with exactly these keys, in this order. */
  objectValues(node: ts.Node | undefined, keys: readonly string[]): ts.Expression[] | undefined {
    if (node === undefined || !ts.isObjectLiteralExpression(node)) return undefined;
    if (node.properties.length !== keys.length) return undefined;
    const values: ts.Expression[] = [];
    for (const [index, property] of node.properties.entries()) {
      const key = keys[index];
      if (key === undefined || !ts.isPropertyAssignment(property)) return undefined;
      const extra =
        carries(property, 'questionToken') ||
        carries(property, 'exclamationToken') ||
        carries(property, 'modifiers');
      if (extra || !this.isIdent(property.name, key)) return undefined;
      values.push(property.initializer);
    }
    return values;
  }

  /** `async () => {...}` or `async ({ page }) => {...}`; returns the body. */
  asyncArrow(node: ts.Node | undefined, withPage: boolean): ts.Block | undefined {
    if (node === undefined || !ts.isArrowFunction(node)) return undefined;
    const modifiers = node.modifiers;
    if (modifiers?.length !== 1 || modifiers[0]?.kind !== ts.SyntaxKind.AsyncKeyword) {
      return undefined;
    }
    if (node.typeParameters !== undefined || node.type !== undefined) return undefined;
    if (!ts.isBlock(node.body)) return undefined;
    return this.parametersMatch(node, withPage) ? node.body : undefined;
  }

  private parametersMatch(node: ts.ArrowFunction, withPage: boolean): boolean {
    if (!withPage) return node.parameters.length === 0;
    const parameter = node.parameters[0];
    if (node.parameters.length !== 1 || parameter === undefined) return false;
    const bare =
      parameter.modifiers === undefined &&
      parameter.dotDotDotToken === undefined &&
      parameter.questionToken === undefined &&
      parameter.type === undefined &&
      parameter.initializer === undefined;
    if (!bare || !ts.isObjectBindingPattern(parameter.name)) return false;
    const element = parameter.name.elements[0];
    return (
      parameter.name.elements.length === 1 &&
      element !== undefined &&
      element.dotDotDotToken === undefined &&
      element.propertyName === undefined &&
      element.initializer === undefined &&
      this.isIdent(element.name, 'page')
    );
  }

  /** A URL literal on the base URL's origin; the base itself is judged by `test.use`. */
  sameOriginUrl(node: ts.Expression | undefined): Refusal {
    if (node === undefined) return undefined;
    const text = this.str(node);
    const origin = text === undefined ? undefined : httpOrigin(text);
    return origin !== undefined && origin === this.baseOrigin ? undefined : this.refuse(node);
  }

  private exactTrue(node: ts.Expression | undefined): boolean {
    return node?.kind === ts.SyntaxKind.TrueKeyword;
  }

  private labelled(strategy: 'label' | 'text'): LocatorSpec {
    return (args, reader) => {
      const options = reader.objectValues(args[1], ['exact']);
      const value = reader.str(args[0]);
      const exact = reader.exactTrue(options?.[0]);
      return args.length === 2 && value !== undefined && exact ? { strategy, value } : undefined;
    };
  }

  private readonly specs = new Map<string, LocatorSpec>([
    [
      'getByRole',
      (args, reader) => {
        const options = reader.objectValues(args[1], ['name', 'exact']);
        const value = reader.str(args[0]);
        const name = reader.str(options?.[0]);
        const exact = reader.exactTrue(options?.[1]);
        if (args.length !== 2 || value === undefined || name === undefined || !exact) {
          return undefined;
        }
        return { strategy: 'role', value, name };
      },
    ],
    ['getByLabel', this.labelled('label')],
    ['getByText', this.labelled('text')],
    [
      'getByTestId',
      (args, reader) => {
        const value = reader.str(args[0]);
        return args.length === 1 && value !== undefined ? { strategy: 'testid', value } : undefined;
      },
    ],
    [
      'locator',
      (args, reader) => {
        const value = reader.str(args[0]);
        return args.length === 1 && value !== undefined ? { strategy: 'css', value } : undefined;
      },
    ],
  ]);

  /** The strings of one of the five emitted locator forms. */
  scriptLocator(node: ts.Expression): ScriptLocator | undefined {
    const call = this.methodCall(node);
    if (call === undefined || !this.isIdent(call.target, 'page')) return undefined;
    return this.specs.get(call.method)?.(call.args, this);
  }

  /** One of the five emitted locator forms, then the locator policy over its strings. */
  locator(node: ts.Expression): Refusal {
    const parsed = this.scriptLocator(node);
    if (parsed === undefined) return this.refuse(node);
    const rule = locatorRefusal(parsed);
    return rule === undefined ? undefined : this.refuse(node, rule);
  }
}
