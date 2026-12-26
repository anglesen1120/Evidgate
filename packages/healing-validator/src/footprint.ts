// What a script says about its build configuration and about the tags the release policy reads,
// taken from the parsed tree alone, so a change is named even when the lint refuses the script.
import ts from 'typescript';

import { allNodes, literalText, memberName, propertyKey } from './ast.js';
import { argumentText } from './detectors/assertions.js';

export interface Footprint {
  readonly buildConfig: readonly string[];
  readonly policy: readonly string[];
}

const PLAYWRIGHT = '@playwright/test';
const CONFIG_CALLS: Readonly<Record<string, true>> = {
  use: true,
  setTimeout: true,
  slow: true,
  configure: true,
};
/** The members of `test` whose first argument is a title the runner reads tags from. */
const TITLED_CALLS: Readonly<Record<string, true>> = {
  describe: true,
  only: true,
  skip: true,
  fixme: true,
  fail: true,
  parallel: true,
  serial: true,
};
const tagWord = /@\S+/g;

/** The name a chain of members and calls starts from: `test` for `test.info().setTimeout`. */
function rootName(node: ts.Expression): string | undefined {
  let current: ts.Expression = node;
  while (
    ts.isPropertyAccessExpression(current) ||
    ts.isElementAccessExpression(current) ||
    ts.isCallExpression(current) ||
    ts.isParenthesizedExpression(current)
  ) {
    current = current.expression;
  }
  return ts.isIdentifier(current) ? current.text : undefined;
}

function foreignModule(specifier: ts.Node | undefined): boolean {
  return specifier !== undefined && literalText(specifier) !== PLAYWRIGHT;
}

/** Whether a node brings in any module other than the Playwright test package. */
function isForeignImport(node: ts.Node): boolean {
  if (ts.isImportDeclaration(node)) return foreignModule(node.moduleSpecifier);
  if (ts.isExportDeclaration(node)) return foreignModule(node.moduleSpecifier);
  if (ts.isImportEqualsDeclaration(node)) return true;
  if (!ts.isCallExpression(node)) return false;
  const loads =
    node.expression.kind === ts.SyntaxKind.ImportKeyword ||
    (ts.isIdentifier(node.expression) && node.expression.text === 'require');
  return loads && foreignModule(node.arguments[0] ?? node);
}

function isConfigCall(node: ts.Node): boolean {
  if (!ts.isCallExpression(node)) return false;
  const name = memberName(node.expression);
  return name !== undefined && CONFIG_CALLS[name] === true && rootName(node.expression) === 'test';
}

function isMemberNamed(node: ts.Node, key: string): node is ts.ObjectLiteralElementLike {
  return (
    (ts.isPropertyAssignment(node) || ts.isShorthandPropertyAssignment(node)) &&
    propertyKey(node.name) === key
  );
}

/** `test(...)`, `test.describe(...)` and the other calls that declare a titled test or group. */
function declaresTest(node: ts.CallExpression): boolean {
  const callee = node.expression;
  if (ts.isIdentifier(callee)) return callee.text === 'test';
  const name = memberName(callee);
  return name !== undefined && TITLED_CALLS[name] === true && rootName(callee) === 'test';
}

/** The tags of a declared test: `@word`s in its title and a `tag` member of its details. */
function tagsOf(call: ts.CallExpression, source: ts.SourceFile): string[] {
  const [title, ...rest] = call.arguments;
  const tags: string[] = [];
  const pending: ts.Node[] = title === undefined ? [] : [title];
  for (let node = pending.pop(); node !== undefined; node = pending.pop()) {
    if (ts.isStringLiteralLike(node)) tags.push(...(node.text.match(tagWord) ?? []));
    else ts.forEachChild(node, (child) => void pending.push(child));
  }
  for (const argument of rest) {
    if (!ts.isObjectLiteralExpression(argument)) continue;
    for (const member of argument.properties) {
      if (isMemberNamed(member, 'tag')) tags.push(argumentText(member, source));
    }
  }
  return tags;
}

export function footprintOf(source: ts.SourceFile): Footprint {
  const buildConfig: string[] = [];
  const policy: string[] = [];
  // A config call is read whole, so a `retries` member inside one is not listed twice.
  let configEnd = 0;
  for (const node of allNodes(source)) {
    if (ts.isCallExpression(node) && declaresTest(node)) policy.push(...tagsOf(node, source));
    if (node.pos < configEnd) continue;
    if (isForeignImport(node) || isConfigCall(node) || isMemberNamed(node, 'retries')) {
      buildConfig.push(argumentText(node, source));
      configEnd = node.end;
    }
  }
  return { buildConfig, policy };
}
