// Reads the assertions of one script as signatures, so two scripts can be compared without
// knowing what a subject locator means. The signature keeps everything a healing change must
// not move: the matcher, its modifiers, its arguments and where the assertion sits.
import ts from 'typescript';

import { allNodes, memberName } from '../ast.js';

export interface AssertionSite {
  /** Two assertions share a signature when a healing change must not tell them apart. */
  readonly signature: string;
  /** Offset of the matcher call in the source text. */
  readonly position: number;
  /** The matcher's name, for pairing an unmatched baseline assertion with a patched one. */
  readonly matcher: string;
}

/** Interns context chains to small integers, so both sides of a comparison share the ids. */
export class ContextTable {
  private readonly ids = new Map<string, number>();

  intern(parent: number, label: string): number {
    const key = `${parent}|${label}`;
    const existing = this.ids.get(key);
    if (existing !== undefined) return existing;
    const id = this.ids.size + 1;
    this.ids.set(key, id);
    return id;
  }
}

const LOGICAL_OPERATORS: ReadonlySet<ts.SyntaxKind> = new Set([
  ts.SyntaxKind.AmpersandAmpersandToken,
  ts.SyntaxKind.BarBarToken,
  ts.SyntaxKind.QuestionQuestionToken,
]);

function isFunctionNode(node: ts.Node): boolean {
  return ts.isFunctionLike(node);
}

function isTestCallback(node: ts.Node, parent: ts.Node): boolean {
  if (!ts.isCallExpression(parent)) return false;
  if (!parent.arguments.some((argument) => argument === node)) return false;
  const callee = parent.expression;
  if (ts.isIdentifier(callee)) return callee.text === 'test';
  if (!ts.isPropertyAccessExpression(callee) && !ts.isElementAccessExpression(callee)) return false;
  if (!ts.isIdentifier(callee.expression) || callee.expression.text !== 'test') return false;
  const name = memberName(callee);
  return name === 'step' || name === 'only' || name === 'skip' || name === 'fixme';
}

/** The construct a child enters from its parent, or `undefined` when it stays in the same scope. */
function childLabel(parent: ts.Node, child: ts.Node): string | undefined {
  if (isFunctionNode(child)) return isTestCallback(child, parent) ? undefined : 'fn';
  if (ts.isIfStatement(parent)) {
    if (child === parent.thenStatement) return 'if:then';
    if (child === parent.elseStatement) return 'if:else';
    return 'if:cond';
  }
  if (ts.isConditionalExpression(parent)) {
    if (child === parent.whenTrue) return 'cond:then';
    if (child === parent.whenFalse) return 'cond:else';
    return 'cond:test';
  }
  if (
    ts.isWhileStatement(parent) ||
    ts.isDoStatement(parent) ||
    ts.isForStatement(parent) ||
    ts.isForInStatement(parent) ||
    ts.isForOfStatement(parent)
  ) {
    return child === parent.statement ? 'loop' : 'loop:head';
  }
  if (ts.isTryStatement(parent)) {
    if (child === parent.tryBlock) return 'try';
    if (child === parent.catchClause) return 'catch';
    return 'finally';
  }
  if (ts.isCatchClause(parent)) return child === parent.block ? undefined : 'catch:var';
  if (ts.isSwitchStatement(parent)) return undefined;
  if (ts.isCaseClause(parent) || ts.isDefaultClause(parent)) return 'case';
  if (
    ts.isBinaryExpression(parent) &&
    LOGICAL_OPERATORS.has(parent.operatorToken.kind) &&
    child === parent.right
  ) {
    return 'logical';
  }
  return undefined;
}

interface JumpInfo {
  /** Whether a statement ends the enclosing block: return, break, continue or throw. */
  readonly contains: ReadonlyMap<ts.Node, boolean>;
  /** For each statement container, the end offset of its first statement that jumps. */
  readonly firstEnd: ReadonlyMap<ts.Node, number>;
}

const JUMP_KINDS: ReadonlySet<ts.SyntaxKind> = new Set([
  ts.SyntaxKind.ReturnStatement,
  ts.SyntaxKind.BreakStatement,
  ts.SyntaxKind.ContinueStatement,
  ts.SyntaxKind.ThrowStatement,
]);

function statementList(node: ts.Node): readonly ts.Statement[] | undefined {
  if (
    ts.isBlock(node) ||
    ts.isSourceFile(node) ||
    ts.isModuleBlock(node) ||
    ts.isCaseClause(node) ||
    ts.isDefaultClause(node)
  ) {
    return node.statements;
  }
  return undefined;
}

function jumpInfo(nodes: readonly ts.Node[]): JumpInfo {
  const contains = new Map<ts.Node, boolean>();
  for (let index = nodes.length - 1; index >= 0; index -= 1) {
    const node = nodes[index];
    if (node === undefined) continue;
    if (isFunctionNode(node)) {
      contains.set(node, false);
      continue;
    }
    if (JUMP_KINDS.has(node.kind)) {
      contains.set(node, true);
      continue;
    }
    let found = false;
    ts.forEachChild(node, (child) => {
      if (contains.get(child) === true) found = true;
    });
    contains.set(node, found);
  }
  const firstEnd = new Map<ts.Node, number>();
  for (const node of nodes) {
    const statements = statementList(node);
    if (statements === undefined) continue;
    const jump = statements.find((statement) => contains.get(statement) === true);
    if (jump !== undefined) firstEnd.set(node, jump.end);
  }
  return { contains, firstEnd };
}

const EXPECT_KINDS: Readonly<Record<string, string>> = { soft: 'soft', poll: 'poll' };

function expectKind(call: ts.CallExpression): string | undefined {
  const callee = call.expression;
  if (ts.isIdentifier(callee)) return callee.text === 'expect' ? 'expect' : undefined;
  if (!ts.isPropertyAccessExpression(callee) && !ts.isElementAccessExpression(callee))
    return undefined;
  if (!ts.isIdentifier(callee.expression) || callee.expression.text !== 'expect') return undefined;
  return EXPECT_KINDS[memberName(callee) ?? ''];
}

/** One node as its leaf tokens, so whitespace, comments and positions do not count. */
export function argumentText(node: ts.Node, source: ts.SourceFile): string {
  const tokens: string[] = [];
  const stack: ts.Node[] = [node];
  while (stack.length > 0) {
    const current = stack.pop();
    if (current === undefined) continue;
    if (ts.isStringLiteralLike(current)) {
      tokens.push(`s${JSON.stringify(current.text)}`);
      continue;
    }
    const children = current.getChildren(source);
    if (children.length === 0) {
      tokens.push(current.getText(source));
      continue;
    }
    for (let index = children.length - 1; index >= 0; index -= 1) {
      const child = children[index];
      if (child !== undefined) stack.push(child);
    }
  }
  return tokens.join(' ');
}

function argumentsText(args: readonly ts.Expression[], source: ts.SourceFile): string {
  return args.map((argument) => argumentText(argument, source)).join(', ');
}

function awaitState(node: ts.Node): string {
  let current: ts.Node = node;
  for (;;) {
    const parent = current.parent;
    if (ts.isParenthesizedExpression(parent)) {
      current = parent;
      continue;
    }
    if (ts.isAwaitExpression(parent)) return 'awaited';
    if (ts.isReturnStatement(parent)) return 'returned';
    if (ts.isArrowFunction(parent) && parent.body === current) return 'returned';
    return 'plain';
  }
}

interface AssertionShape {
  readonly kind: string;
  readonly modifiers: readonly string[];
  readonly matcher: string;
  readonly matcherArgs: string;
  readonly expectArgs: string;
  readonly await: string;
  readonly optional: boolean;
}

const MODIFIERS: Readonly<Record<string, true>> = { not: true, resolves: true, rejects: true };

function assertionShape(
  call: ts.CallExpression,
  source: ts.SourceFile,
): AssertionShape | undefined {
  const callee = call.expression;
  if (!ts.isPropertyAccessExpression(callee) && !ts.isElementAccessExpression(callee))
    return undefined;
  let optional = call.questionDotToken !== undefined || callee.questionDotToken !== undefined;
  let current: ts.Expression = callee.expression;
  const modifiers: string[] = [];
  for (;;) {
    if (!ts.isPropertyAccessExpression(current) && !ts.isElementAccessExpression(current)) break;
    const name = memberName(current);
    if (name === undefined || !Object.hasOwn(MODIFIERS, name)) break;
    modifiers.push(name);
    if (current.questionDotToken !== undefined) optional = true;
    current = current.expression;
  }
  if (!ts.isCallExpression(current)) return undefined;
  const kind = expectKind(current);
  if (kind === undefined) return undefined;
  if (current.questionDotToken !== undefined) optional = true;
  const matcher = memberName(callee);
  return {
    kind,
    modifiers: modifiers.reverse(),
    matcher: matcher ?? '?',
    matcherArgs: argumentsText(call.arguments, source),
    expectArgs: argumentsText(current.arguments.slice(1), source),
    await: awaitState(call),
    optional,
  };
}

/** The assertions of one source file in source order. */
export function collectAssertions(source: ts.SourceFile, table: ContextTable): AssertionSite[] {
  const nodes = allNodes(source);
  const jumps = jumpInfo(nodes);
  const root = table.intern(0, 'root');
  const contexts = new Map<ts.Node, { id: number; jumped: boolean }>();
  contexts.set(source, { id: root, jumped: false });
  const sites: AssertionSite[] = [];
  for (const node of nodes) {
    if (node === source) continue;
    const parent = node.parent;
    const parentContext = contexts.get(parent) ?? { id: root, jumped: false };
    const jumpEnd = jumps.firstEnd.get(parent);
    // `pos` includes the trivia before the node, which begins where the jump ended.
    const jumped = parentContext.jumped || (jumpEnd !== undefined && node.pos >= jumpEnd);
    const label = childLabel(parent, node);
    const id = label === undefined ? parentContext.id : table.intern(parentContext.id, label);
    contexts.set(node, { id, jumped });
    if (!ts.isCallExpression(node)) continue;
    const shape = assertionShape(node, source);
    if (shape === undefined) continue;
    const signature = JSON.stringify([
      shape.kind,
      shape.modifiers,
      shape.matcher,
      shape.matcherArgs,
      shape.expectArgs,
      shape.await,
      shape.optional,
      id,
      jumped,
    ]);
    sites.push({ signature, position: node.getStart(source), matcher: shape.matcher });
  }
  return sites;
}
