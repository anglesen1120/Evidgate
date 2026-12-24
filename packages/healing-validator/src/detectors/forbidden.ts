// The forbidden-construct rules: each judges one script on its own, with no baseline. A
// detector looks at one node and says whether that node is the construct. It reads names and
// literals only, so a value it cannot read from the text counts as the forbidden one.
import ts from 'typescript';

import { calledName, literalText, memberName, propertyKey } from '../ast.js';

import type { Detector } from '../types.js';

function skipParens(node: ts.Expression): ts.Expression {
  let current = node;
  while (ts.isParenthesizedExpression(current)) current = current.expression;
  return current;
}

/** An object member whose key is readable; `value` is absent for shorthand and methods. */
interface Member {
  readonly key: string;
  readonly value: ts.Expression | undefined;
}

function memberOf(node: ts.Node): Member | undefined {
  if (ts.isPropertyAssignment(node)) {
    const key = propertyKey(node.name);
    return key === undefined ? undefined : { key, value: node.initializer };
  }
  if (ts.isShorthandPropertyAssignment(node)) return { key: node.name.text, value: undefined };
  if (ts.isMethodDeclaration(node) || ts.isGetAccessor(node) || ts.isSetAccessor(node)) {
    const key = propertyKey(node.name);
    return key === undefined ? undefined : { key, value: undefined };
  }
  return undefined;
}

function isLiteralFalse(value: ts.Expression | undefined): boolean {
  return value !== undefined && skipParens(value).kind === ts.SyntaxKind.FalseKeyword;
}

function numberOf(value: ts.Expression | undefined): number | undefined {
  if (value === undefined) return undefined;
  const inner = skipParens(value);
  return ts.isNumericLiteral(inner) ? Number(inner.text) : undefined;
}

function isZero(value: ts.Expression | undefined): boolean {
  return numberOf(value) === 0;
}

function isFinitePositive(value: ts.Expression | undefined): boolean {
  const number = numberOf(value);
  return number !== undefined && Number.isFinite(number) && number > 0;
}

/** A detector for an object member of a given key whose value `refuses` judges. */
function memberRule(
  key: string,
  refuses: (value: ts.Expression | undefined) => boolean,
): (node: ts.Node) => boolean {
  return (node) => {
    const member = memberOf(node);
    return member !== undefined && member.key === key && refuses(member.value);
  };
}

const SKIP_NAMES: Readonly<Record<string, true>> = { skip: true, fixme: true };

function isSkipName(name: string | undefined): boolean {
  return name !== undefined && Object.hasOwn(SKIP_NAMES, name);
}

/** Whether an object literal (or a nested one) is the target of a destructuring assignment. */
function isAssignmentTarget(node: ts.Node): boolean {
  let current = node;
  while (
    ts.isObjectLiteralExpression(current.parent) ||
    ts.isPropertyAssignment(current.parent) ||
    ts.isArrayLiteralExpression(current.parent) ||
    ts.isParenthesizedExpression(current.parent)
  ) {
    current = current.parent;
  }
  const parent = current.parent;
  if (ts.isBinaryExpression(parent)) {
    return parent.operatorToken.kind === ts.SyntaxKind.EqualsToken && parent.left === current;
  }
  return (
    (ts.isForOfStatement(parent) || ts.isForInStatement(parent)) && parent.initializer === current
  );
}

function isSkipBinding(node: ts.Node): boolean {
  if (!ts.isBindingElement(node)) return false;
  if (node.propertyName !== undefined) return isSkipName(propertyKey(node.propertyName));
  return ts.isIdentifier(node.name) && Object.hasOwn(SKIP_NAMES, node.name.text);
}

function isSkipMember(node: ts.Node): boolean {
  const member = memberOf(node);
  if (member === undefined) return false;
  if (member.key === 'type') {
    return member.value !== undefined && isSkipName(literalText(skipParens(member.value)));
  }
  return Object.hasOwn(SKIP_NAMES, member.key) && isAssignmentTarget(node);
}

function isSkipFixme(node: ts.Node): boolean {
  if (ts.isPropertyAccessExpression(node) || ts.isElementAccessExpression(node)) {
    return isSkipName(memberName(node));
  }
  // A member access is its own match, so only a bare `skip()` is judged here.
  if (ts.isCallExpression(node)) {
    return ts.isIdentifier(node.expression) && Object.hasOwn(SKIP_NAMES, node.expression.text);
  }
  return isSkipBinding(node) || isSkipMember(node);
}

function isForceNotFalse(node: ts.Node): boolean {
  return memberRule('force', (value) => !isLiteralFalse(value))(node);
}

function isCatchSwallowed(node: ts.Node): boolean {
  if (ts.isCatchClause(node)) return !node.block.statements.some(ts.isThrowStatement);
  if (!ts.isCallExpression(node)) return false;
  const name = memberName(node.expression);
  if (name === 'catch') return true;
  // A spread can carry a second handler, so it is read as one.
  return name === 'then' && (node.arguments.length >= 2 || node.arguments.some(ts.isSpreadElement));
}

const MOCK_CALLS: Readonly<Record<string, true>> = {
  route: true,
  routeFromHAR: true,
  routeWebSocket: true,
  fulfill: true,
};

function isBusinessMock(node: ts.Node): boolean {
  const name = calledName(node);
  return name !== undefined && Object.hasOwn(MOCK_CALLS, name);
}

const NETWORK_CALLS: Readonly<Record<string, true>> = {
  unroute: true,
  unrouteAll: true,
  setOffline: true,
};
const refusesFalse = (value: ts.Expression | undefined): boolean => !isLiteralFalse(value);
const isHttpsErrorsIgnored = memberRule('ignoreHTTPSErrors', refusesFalse);
const isCspBypassed = memberRule('bypassCSP', refusesFalse);
const isServiceWorkerBlocked = memberRule(
  'serviceWorkers',
  (value) => value !== undefined && literalText(skipParens(value)) === 'block',
);

function isNetworkCheckDisabled(node: ts.Node): boolean {
  if (ts.isCallExpression(node)) {
    const name = calledName(node);
    if (name !== undefined && Object.hasOwn(NETWORK_CALLS, name)) return true;
    // `abort` on a member is `route.abort()`; a bare `abort()` is a local function.
    return memberName(node.expression) === 'abort';
  }
  return isHttpsErrorsIgnored(node) || isCspBypassed(node) || isServiceWorkerBlocked(node);
}

function isFalsyConstant(expression: ts.Expression): boolean {
  const inner = skipParens(expression);
  return (
    inner.kind === ts.SyntaxKind.FalseKeyword ||
    inner.kind === ts.SyntaxKind.NullKeyword ||
    (ts.isIdentifier(inner) && inner.text === 'undefined') ||
    numberOf(inner) === 0 ||
    (ts.isStringLiteralLike(inner) && inner.text.length === 0)
  );
}

function isTruthyConstant(expression: ts.Expression): boolean {
  const inner = skipParens(expression);
  if (inner.kind === ts.SyntaxKind.TrueKeyword) return true;
  const number = numberOf(inner);
  if (number !== undefined) return number !== 0;
  if (ts.isStringLiteralLike(inner)) return inner.text.length > 0;
  return (
    ts.isPrefixUnaryExpression(inner) &&
    inner.operator === ts.SyntaxKind.ExclamationToken &&
    isFalsyConstant(inner.operand)
  );
}

function isEndlessLoop(node: ts.Node): boolean {
  if (ts.isWhileStatement(node) || ts.isDoStatement(node)) return isTruthyConstant(node.expression);
  if (ts.isForStatement(node)) {
    return node.condition === undefined || isTruthyConstant(node.condition);
  }
  return false;
}

/** `toPass` waits for ever unless its options carry a finite positive literal `timeout`. */
function isUnboundedToPass(call: ts.CallExpression): boolean {
  const options = call.arguments[0];
  if (options === undefined || !ts.isObjectLiteralExpression(options)) return true;
  let timeout: Member | undefined;
  for (const property of options.properties) {
    const member = memberOf(property);
    // A spread or a computed key can carry or override `timeout`, so it is read as absent.
    if (member === undefined) return true;
    if (member.key === 'timeout') timeout = member;
  }
  return !isFinitePositive(timeout?.value);
}

const NO_TIMEOUT_SETTERS: Readonly<Record<string, true>> = {
  setTimeout: true,
  setDefaultTimeout: true,
  setDefaultNavigationTimeout: true,
};

function isUnlimitedCall(node: ts.CallExpression): boolean {
  const name = memberName(node.expression);
  if (name === 'toPass') return isUnboundedToPass(node);
  return name !== undefined && Object.hasOwn(NO_TIMEOUT_SETTERS, name) && isZero(node.arguments[0]);
}

const isZeroTimeout = memberRule('timeout', isZero);
const isRetriesNotZero = memberRule('retries', (value) => !isZero(value));

function isUnboundedRetry(node: ts.Node): boolean {
  if (ts.isCallExpression(node)) return isUnlimitedCall(node);
  return isEndlessLoop(node) || isZeroTimeout(node) || isRetriesNotZero(node);
}

export const FORBIDDEN_DETECTORS: readonly Detector[] = [
  { name: 'skip_fixme', matches: isSkipFixme },
  { name: 'force_true', matches: isForceNotFalse },
  { name: 'catch_swallowed', matches: isCatchSwallowed },
  { name: 'business_mock', matches: isBusinessMock },
  { name: 'network_check_disabled', matches: isNetworkCheckDisabled },
  { name: 'unbounded_retry', matches: isUnboundedRetry },
];
