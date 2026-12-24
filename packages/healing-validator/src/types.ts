import type { ReasonCode, RuleId } from './rules.js';
import type ts from 'typescript';

export type Verdict = 'accept' | 'reject';

/** One refusal. Carries positions and ids only, never text from the judged source. */
export interface Finding {
  readonly rule_id: RuleId;
  readonly reason_code: ReasonCode;
  readonly verdict: 'reject';
  /** 1-based. */
  readonly line: number;
  /** 1-based, in UTF-16 units. */
  readonly column: number;
  /** 1-based ordinal of the enclosing `test.step`, when there is one. */
  readonly step?: number;
}

/** One rule's answer over a whole input. */
export interface CheckResult {
  readonly name: RuleId;
  readonly verdict: Verdict;
  readonly reason_code?: ReasonCode;
}

export interface LintResult {
  readonly verdict: Verdict;
  /** The first finding's reason; absent on `accept`. */
  readonly reason_code?: ReasonCode;
  readonly reason_spec_version: number;
  readonly checks: readonly CheckResult[];
  /** Capped; `checks` still reports every rule that fired. */
  readonly findings: readonly Finding[];
}

/** A rule judged node by node over one source file. */
export interface Detector {
  readonly name: RuleId;
  readonly matches: (node: ts.Node) => boolean;
}

/** A place in one source file that a whole-file check refuses. */
export interface Violation {
  readonly rule_id: RuleId;
  /** Offset in the source text. */
  readonly position: number;
}
