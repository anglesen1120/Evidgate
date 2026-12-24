// Small readers of the syntax tree shared by the detectors. All of them are iterative or
// look one level down, so a deeply nested input cannot exhaust the stack here.
import ts from 'typescript';

/** Every node of the file in source order. */
export function allNodes(source: ts.SourceFile): ts.Node[] {
  const nodes: ts.Node[] = [];
  const pending: ts.Node[] = [source];
  const children: ts.Node[] = [];
  const collect = (child: ts.Node): void => {
    children.push(child);
  };
  let node = pending.pop();
  while (node !== undefined) {
    nodes.push(node);
    children.length = 0;
    ts.forEachChild(node, collect);
    for (let index = children.length - 1; index >= 0; index -= 1) {
      const child = children[index];
      if (child !== undefined) pending.push(child);
    }
    node = pending.pop();
  }
  return nodes;
}

/** The text of a string literal or a template without substitutions. */
export function literalText(node: ts.Node | undefined): string | undefined {
  return node !== undefined && ts.isStringLiteralLike(node) ? node.text : undefined;
}

/** The member a property access or a literal element access names, escapes resolved. */
export function memberName(node: ts.Node): string | undefined {
  if (ts.isPropertyAccessExpression(node)) return node.name.text;
  if (ts.isElementAccessExpression(node)) return literalText(node.argumentExpression);
  return undefined;
}

/** The name a call goes through: `fill` for `a.fill()` and `a['fill']()`, `skip` for `skip()`. */
export function calledName(node: ts.Node): string | undefined {
  if (!ts.isCallExpression(node)) return undefined;
  const callee = node.expression;
  return ts.isIdentifier(callee) ? callee.text : memberName(callee);
}

/** The key of an object member, when it can be read without running anything. */
export function propertyKey(name: ts.PropertyName): string | undefined {
  if (ts.isIdentifier(name) || ts.isStringLiteralLike(name)) return name.text;
  if (ts.isComputedPropertyName(name)) return literalText(name.expression);
  return undefined;
}
