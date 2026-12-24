// Turns untrusted text into a syntax tree or a refusal. Only the parser reads the text: no
// program is created, no module is resolved and nothing is evaluated.
import ts from 'typescript';

import type { RuleId } from './rules.js';

export const MAX_SOURCE_BYTES = 1024 * 1024;
/** Far above the emitted grammar's depth; it bounds the parser's recursion on brackets. */
export const MAX_NESTING = 64;

export type ParseResult =
  | { readonly ok: true; readonly source: ts.SourceFile }
  | { readonly ok: false; readonly rule: RuleId };

interface ParsedSourceFile extends ts.SourceFile {
  /** Set by the parser; not in the public typings. */
  readonly parseDiagnostics?: readonly ts.Diagnostic[];
}

const loneSurrogate = /\p{Surrogate}/u;

function tooDeep(text: string): boolean {
  const scanner = ts.createScanner(ts.ScriptTarget.Latest, true, ts.LanguageVariant.Standard, text);
  const open: ('bracket' | 'template')[] = [];
  let token = scanner.scan();
  while (token !== ts.SyntaxKind.EndOfFileToken) {
    if (
      token === ts.SyntaxKind.OpenParenToken ||
      token === ts.SyntaxKind.OpenBracketToken ||
      token === ts.SyntaxKind.OpenBraceToken
    ) {
      open.push('bracket');
    } else if (token === ts.SyntaxKind.TemplateHead) {
      open.push('template');
    } else if (
      token === ts.SyntaxKind.CloseParenToken ||
      token === ts.SyntaxKind.CloseBracketToken
    ) {
      open.pop();
    } else if (token === ts.SyntaxKind.CloseBraceToken) {
      if (open.at(-1) !== 'template') open.pop();
      else if (scanner.reScanTemplateToken(false) === ts.SyntaxKind.TemplateTail) open.pop();
    }
    if (open.length > MAX_NESTING) return true;
    token = scanner.scan();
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

export function parseScript(text: string): ParseResult {
  // A UTF-16 unit is at least one UTF-8 byte, so the length check spares encoding a huge input.
  if (text.length > MAX_SOURCE_BYTES || Buffer.byteLength(text, 'utf8') > MAX_SOURCE_BYTES) {
    return { ok: false, rule: 'input_size' };
  }
  const refused = { ok: false, rule: 'input_syntax' } as const;
  if (text.trim().length === 0 || loneSurrogate.test(text)) return refused;
  let source: ParsedSourceFile;
  try {
    if (tooDeep(text)) return refused;
    source = createSource(text);
  } catch {
    // A stack overflow leaves the shared parser mid-file; one complete parse resets it.
    createSource('');
    return refused;
  }
  return source.parseDiagnostics?.length === 0 ? { ok: true, source } : refused;
}
