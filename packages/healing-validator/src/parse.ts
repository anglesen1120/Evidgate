// Turns untrusted text into a syntax tree or a refusal. Only the parser reads the text: no
// program is created, no module is resolved and nothing is evaluated.
import ts from 'typescript';

import type { RuleId } from './rules.js';

export const MAX_SOURCE_BYTES = 1024 * 1024;
/** Far above the emitted grammar's depth; it bounds the parser's recursion on brackets. */
export const MAX_NESTING = 64;
/**
 * The parser may read a parenthesised group twice before it knows whether an arrow function
 * starts there, so its time doubles with each level. An emitted script needs four.
 */
export const MAX_PAREN_DEPTH = 6;

/**
 * Tokens no emitted script has and the pre-scan cannot follow: after `<` the parser tries type
 * arguments and reads the same text again, and after `/` or `${` only the parser knows where a
 * regular expression or template ends, which hides brackets from the depth count. The pre-scan
 * answers the common cases at once; the time budget bounds the rest.
 */
const unsupported: ReadonlySet<ts.SyntaxKind> = new Set([
  ts.SyntaxKind.LessThanToken,
  ts.SyntaxKind.LessThanEqualsToken,
  ts.SyntaxKind.LessThanLessThanToken,
  ts.SyntaxKind.LessThanLessThanEqualsToken,
  ts.SyntaxKind.LessThanSlashToken,
  ts.SyntaxKind.SlashToken,
  ts.SyntaxKind.SlashEqualsToken,
  ts.SyntaxKind.TemplateHead,
]);

const closers: ReadonlyMap<ts.SyntaxKind, ts.SyntaxKind> = new Map([
  [ts.SyntaxKind.CloseParenToken, ts.SyntaxKind.OpenParenToken],
  [ts.SyntaxKind.CloseBracketToken, ts.SyntaxKind.OpenBracketToken],
  [ts.SyntaxKind.CloseBraceToken, ts.SyntaxKind.OpenBraceToken],
]);

export type ParseResult =
  | { readonly ok: true; readonly source: ts.SourceFile }
  | { readonly ok: false; readonly rule: RuleId };

interface ParsedSourceFile extends ts.SourceFile {
  /** Set by the parser; not in the public typings. */
  readonly parseDiagnostics?: readonly ts.Diagnostic[];
}

export const loneSurrogate = /\p{Surrogate}/u;

/** Whether a known shape would make the parser slow or overflow it; judged on tokens only. */
function tooCostly(text: string): boolean {
  const scanner = ts.createScanner(ts.ScriptTarget.Latest, true, ts.LanguageVariant.Standard, text);
  const open: ts.SyntaxKind[] = [];
  let parens = 0;
  for (let token = scanner.scan(); token !== ts.SyntaxKind.EndOfFileToken; token = scanner.scan()) {
    if (unsupported.has(token)) return true;
    if (
      token === ts.SyntaxKind.OpenParenToken ||
      token === ts.SyntaxKind.OpenBracketToken ||
      token === ts.SyntaxKind.OpenBraceToken
    ) {
      open.push(token);
      if (token === ts.SyntaxKind.OpenParenToken) parens += 1;
    } else if (closers.get(token) === open.at(-1) && open.length > 0) {
      // A closer that does not match is left uncounted, so the depth is never under-counted.
      open.pop();
      if (token === ts.SyntaxKind.CloseParenToken) parens -= 1;
    }
    if (open.length > MAX_NESTING || parens > MAX_PAREN_DEPTH) return true;
  }
  return false;
}

function createSource(text: string): ts.SourceFile {
  return ts.createSourceFile(
    'script.spec.ts',
    text,
    { languageVersion: ts.ScriptTarget.Latest, jsDocParsingMode: ts.JSDocParsingMode.ParseNone },
    true,
    ts.ScriptKind.TS,
  );
}

/** A parse cut off mid-file leaves the shared parser dirty; one complete parse resets it. */
export function resetParser(): void {
  createSource('');
}

export function parseScript(text: string): ParseResult {
  // A UTF-16 unit is at least one UTF-8 byte, so the length check spares encoding a huge input.
  if (text.length > MAX_SOURCE_BYTES || Buffer.byteLength(text, 'utf8') > MAX_SOURCE_BYTES) {
    return { ok: false, rule: 'input_size' };
  }
  const refused = { ok: false, rule: 'input_syntax' } as const;
  if (text.trim().length === 0 || loneSurrogate.test(text)) return refused;
  let source: ParsedSourceFile;
  try {
    if (tooCostly(text)) return refused;
    source = createSource(text);
  } catch {
    resetParser();
    return refused;
  }
  return source.parseDiagnostics?.length === 0 ? { ok: true, source } : refused;
}
