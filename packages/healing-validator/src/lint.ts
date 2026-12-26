// The one entry point that judges a single script: the named detectors first, so a finding
// carries its own reason, then the closed grammar, which refuses whatever else is there.
import ts from 'typescript';

import { allNodes, memberName } from './ast.js';
import { withinBudget } from './budget.js';
import { FORBIDDEN_DETECTORS } from './detectors/forbidden.js';
import { LOCATOR_DETECTORS } from './detectors/locator.js';
import { grammarViolations } from './grammar.js';
import { loadViolation } from './loadable.js';
import { parseScript, resetParser } from './parse.js';
import { MAX_FINDINGS, REASON_SPEC_VERSION, RULES, reasonFor, type RuleId } from './rules.js';

import type { CheckResult, Detector, Finding, LintResult, Violation } from './types.js';

export const SCRIPT_DETECTORS: readonly Detector[] = [...FORBIDDEN_DETECTORS, ...LOCATOR_DETECTORS];

const scriptRules: readonly RuleId[] = RULES.filter(
  (rule) => rule.input === 'any' || rule.input === 'script',
).map((rule) => rule.rule_id);

interface StepSpan {
  readonly start: number;
  readonly end: number;
  readonly step: number;
}

/** `getStart` rescans the comments before a node, and every link of a chain starts alike. */
function startReader(source: ts.SourceFile): (node: ts.Node) => number {
  const starts = new Map<number, number>();
  return (node) => {
    let start = starts.get(node.pos);
    if (start === undefined) {
      start = node.getStart(source);
      starts.set(node.pos, start);
    }
    return start;
  };
}

function stepSpans(nodes: readonly ts.Node[], startOf: (node: ts.Node) => number): StepSpan[] {
  const spans: StepSpan[] = [];
  for (const node of nodes) {
    if (!ts.isCallExpression(node) || memberName(node.expression) !== 'step') continue;
    spans.push({ start: startOf(node), end: node.end, step: spans.length + 1 });
  }
  return spans;
}

function toFinding(
  violation: Violation,
  source: ts.SourceFile,
  steps: readonly StepSpan[],
): Finding {
  const { line, character } = source.getLineAndCharacterOfPosition(violation.position);
  // Spans are in source order, so the last one containing the position is the innermost.
  let span: StepSpan | undefined;
  for (const entry of steps) {
    if (entry.start <= violation.position && violation.position < entry.end) span = entry;
  }
  return {
    rule_id: violation.rule_id,
    reason_code: reasonFor(violation.rule_id),
    verdict: 'reject',
    line: line + 1,
    column: character + 1,
    ...(span === undefined ? {} : { step: span.step }),
  };
}

function result(findings: readonly Finding[], fired: ReadonlySet<RuleId>): LintResult {
  const checks: CheckResult[] = scriptRules.map((name) =>
    fired.has(name)
      ? { name, verdict: 'reject', reason_code: reasonFor(name) }
      : { name, verdict: 'accept' },
  );
  const first = findings[0];
  return {
    verdict: fired.size === 0 ? 'accept' : 'reject',
    ...(first === undefined ? {} : { reason_code: first.reason_code }),
    reason_spec_version: REASON_SPEC_VERSION,
    checks,
    findings,
  };
}

/** The answer for a source that could not be judged at all. */
export function refusedInput(rule: RuleId): LintResult {
  return result(
    [{ rule_id: rule, reason_code: reasonFor(rule), verdict: 'reject', line: 1, column: 1 }],
    new Set([rule]),
  );
}

/** The locator rules fire from their detector and from the grammar; report each place once. */
function distinct(violations: readonly Violation[]): Violation[] {
  const seen = new Set<string>();
  return violations.filter((violation) => {
    const key = `${violation.rule_id}:${violation.position}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

function judge(source: ts.SourceFile): LintResult {
  const nodes = allNodes(source);
  const startOf = startReader(source);
  const violations: Violation[] = [];
  for (const detector of SCRIPT_DETECTORS) {
    for (const node of nodes) {
      if (detector.matches(node)) {
        violations.push({ rule_id: detector.name, position: startOf(node) });
      }
    }
  }
  const grammar = grammarViolations(source);
  violations.push(...grammar);
  if (violations.length === 0) {
    const loadable = loadViolation(source);
    if (loadable !== undefined) violations.push(loadable);
  }
  const fired = new Set(violations.map((violation) => violation.rule_id));
  // The grammar stops at the cap, so it has not accepted what it did not reach.
  if (grammar.length >= MAX_FINDINGS) fired.add('closed_grammar');
  const steps = stepSpans(nodes, startOf);
  return result(
    distinct(violations)
      .slice(0, MAX_FINDINGS)
      .map((violation) => toFinding(violation, source, steps)),
    fired,
  );
}

export interface Inspected {
  /** Absent when the text could not be parsed. */
  readonly source?: ts.SourceFile;
  readonly result: LintResult;
}

/** Parses and lints with no time budget of its own; the caller runs it inside one. */
export function inspectScript(text: string): Inspected {
  const parsed = parseScript(text);
  return parsed.ok
    ? { source: parsed.source, result: judge(parsed.source) }
    : { result: refusedInput(parsed.rule) };
}

/** Judges one generated script on its own. Never throws and never passes what it cannot read. */
export function lintScript(text: string): LintResult {
  try {
    return withinBudget(() => inspectScript(text).result);
  } catch {
    resetParser();
    return refusedInput('input_syntax');
  }
}
