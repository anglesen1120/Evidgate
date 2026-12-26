// Text Playwright cannot load although the TypeScript parser accepts it: a line break before
// `=>` or after `throw`, an invisible character between tokens, a legacy octal escape. The
// grammar has accepted the shape; V8 has the last word on the syntax, and only compiles.
import vm from 'node:vm';

import ts from 'typescript';

import type { Violation } from './types.js';

const asciiOnly = /^[\t\r\n\u0020-\u007e]*$/;

/**
 * Compiles the script as strict code, without running it. The import line is cut out first
 * (a script cannot hold one): its text is judged here instead, as plain ASCII.
 */
export function loadViolation(source: ts.SourceFile): Violation | undefined {
  const refused: Violation = { rule_id: 'input_syntax', position: 0 };
  const first = source.statements[0];
  if (first === undefined) return refused;
  const start = first.getStart(source);
  if (!asciiOnly.test(source.text.slice(start, first.end))) return refused;
  try {
    new vm.Script(`"use strict";${source.text.slice(0, start)}${source.text.slice(first.end)}`);
  } catch {
    return refused;
  }
  return undefined;
}
