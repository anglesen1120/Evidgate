// Comments are trivia, so the syntax tree does not hold them and an allowlist over nodes cannot
// see one. A directive (`// @ts-ignore`, `/* eslint-disable */`, `/// <reference>`) changes how
// tools read the file, so the only comment allowed is the script's own id header.
//
// The scan is token by token. A template or a regex literal could make it split the text
// wrongly, but the grammar refuses both, so the scan is exact wherever the tree is accepted and
// only the count of extra reports can differ where it is not.
import ts from 'typescript';

import type { Sink } from './grammarShapes.js';

const HEADER =
  /^\/\/ evidgate\.script: [0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

const COMMENT_KINDS: ReadonlySet<ts.SyntaxKind> = new Set([
  ts.SyntaxKind.SingleLineCommentTrivia,
  ts.SyntaxKind.MultiLineCommentTrivia,
  ts.SyntaxKind.ShebangTrivia,
  ts.SyntaxKind.ConflictMarkerTrivia,
]);

export function commentViolations(source: ts.SourceFile, sink: Sink): void {
  const scanner = ts.createScanner(
    ts.ScriptTarget.Latest,
    false,
    ts.LanguageVariant.Standard,
    source.text,
  );
  let kind = scanner.scan();
  while (kind !== ts.SyntaxKind.EndOfFileToken && !sink.full) {
    if (COMMENT_KINDS.has(kind)) {
      const position = scanner.getTokenStart();
      const header =
        position === 0 &&
        kind === ts.SyntaxKind.SingleLineCommentTrivia &&
        HEADER.test(scanner.getTokenText());
      if (!header) sink.add({ rule_id: 'closed_grammar', position });
    }
    kind = scanner.scan();
  }
}
