// Compares the assertions of a baseline script with a patched one. This is not a verdict on
// the patch: it answers only the two checks that need a baseline (assertion_removed and
// assertion_weakened) and has no top-level verdict. No mechanics allowlist exists yet, so a
// clean report must not be read as accepting the patch. A subject changed to another element
// keeps the same signature and is out of scope here; that needs a semantic check.
import { withinBudget } from './budget.js';
import { collectAssertions, ContextTable, type AssertionSite } from './detectors/assertions.js';
import { parseScript, resetParser } from './parse.js';
import {
  MAX_FINDINGS,
  REASON_SPEC_VERSION,
  RULES,
  reasonFor,
  type ReasonCode,
  type RuleId,
} from './rules.js';

import type ts from 'typescript';
import type { CheckResult, Finding } from './types.js';

export type PatchFinding = Finding & { readonly source: 'baseline' | 'patched' };

export interface PatchDetectorReport {
  readonly reason_spec_version: number;
  /** The first finding's reason; absent when both checks accept. */
  readonly reason_code?: ReasonCode;
  readonly checks: readonly CheckResult[];
  /** Capped; `checks` still reports every rule that fired. */
  readonly findings: readonly PatchFinding[];
}

type Side = 'baseline' | 'patched';

const PATCH_RULES: readonly RuleId[] = RULES.filter((rule) => rule.input === 'baseline_pair').map(
  (rule) => rule.rule_id,
);

interface Refusal {
  readonly source: Side;
  readonly rule: RuleId;
}

/** A report for input that could not be judged: never clean, and it names the refused side. */
function refusalReport(refusals: readonly Refusal[]): PatchDetectorReport {
  const rules: RuleId[] = [];
  for (const refusal of refusals) {
    if (!rules.includes(refusal.rule)) rules.push(refusal.rule);
  }
  const checks: CheckResult[] = rules.map((name) => ({
    name,
    verdict: 'reject',
    reason_code: reasonFor(name),
  }));
  const findings: PatchFinding[] = refusals.map((refusal) => ({
    rule_id: refusal.rule,
    reason_code: reasonFor(refusal.rule),
    verdict: 'reject',
    line: 1,
    column: 1,
    source: refusal.source,
  }));
  const first = findings[0];
  return {
    reason_spec_version: REASON_SPEC_VERSION,
    ...(first === undefined ? {} : { reason_code: first.reason_code }),
    checks,
    findings,
  };
}

/** Pairs identical signatures as multisets; returns the unmatched baseline and patched sites. */
function unmatchedSites(
  baseline: readonly AssertionSite[],
  patched: readonly AssertionSite[],
): { base: number[]; patchedMatchers: string[] } {
  const bySignature = new Map<string, number[]>();
  baseline.forEach((site, index) => {
    const list = bySignature.get(site.signature);
    if (list === undefined) bySignature.set(site.signature, [index]);
    else list.push(index);
  });
  const matched = new Set<number>();
  const patchedMatchers: string[] = [];
  for (const site of patched) {
    const index = bySignature.get(site.signature)?.pop();
    if (index === undefined) patchedMatchers.push(site.matcher);
    else matched.add(index);
  }
  const base: number[] = [];
  baseline.forEach((_site, index) => {
    if (!matched.has(index)) base.push(index);
  });
  return { base, patchedMatchers };
}

/**
 * Splits unmatched baseline assertions: `weakCount` of them are weakened, the rest removed.
 * Those sharing a matcher name with an unmatched patched assertion pair first, so a finding
 * points at the closest partner; the rest follow in source order.
 */
function chooseWeakened(
  baseline: readonly AssertionSite[],
  unmatchedBase: readonly number[],
  patchedMatchers: readonly string[],
  weakCount: number,
): { weak: Set<number>; removed: Set<number> } {
  const available = new Map<string, number>();
  for (const matcher of patchedMatchers) {
    available.set(matcher, (available.get(matcher) ?? 0) + 1);
  }
  const weak = new Set<number>();
  const rest: number[] = [];
  for (const index of unmatchedBase) {
    const site = baseline[index];
    const count = site === undefined ? 0 : (available.get(site.matcher) ?? 0);
    if (weak.size < weakCount && count > 0 && site !== undefined) {
      available.set(site.matcher, count - 1);
      weak.add(index);
    } else {
      rest.push(index);
    }
  }
  for (const index of rest) {
    if (weak.size >= weakCount) break;
    weak.add(index);
  }
  const removed = new Set(unmatchedBase.filter((index) => !weak.has(index)));
  return { weak, removed };
}

function pairReport(
  baseline: readonly AssertionSite[],
  patched: readonly AssertionSite[],
  source: ts.SourceFile,
): PatchDetectorReport {
  const { base: unmatchedBase, patchedMatchers } = unmatchedSites(baseline, patched);
  const weakCount = Math.min(unmatchedBase.length, patchedMatchers.length);
  const { weak, removed } = chooseWeakened(baseline, unmatchedBase, patchedMatchers, weakCount);
  const findings: PatchFinding[] = [];
  baseline.forEach((site, index) => {
    const rule = weak.has(index)
      ? 'assertion_weakened'
      : removed.has(index)
        ? 'assertion_removed'
        : undefined;
    if (rule === undefined) return;
    const { line, character } = source.getLineAndCharacterOfPosition(site.position);
    findings.push({
      rule_id: rule,
      reason_code: reasonFor(rule),
      verdict: 'reject',
      line: line + 1,
      column: character + 1,
      source: 'baseline',
    });
  });
  const fired = new Set(findings.map((finding) => finding.rule_id));
  const checks: CheckResult[] = PATCH_RULES.map((name) =>
    fired.has(name)
      ? { name, verdict: 'reject', reason_code: reasonFor(name) }
      : { name, verdict: 'accept' },
  );
  const first = findings[0];
  return {
    reason_spec_version: REASON_SPEC_VERSION,
    ...(first === undefined ? {} : { reason_code: first.reason_code }),
    checks,
    findings: findings.slice(0, MAX_FINDINGS),
  };
}

/**
 * Runs the two baseline checks over a baseline and a patched script. Refused input (size or
 * syntax) reports the refusing rule and the side, never a clean report; an internal failure
 * is reported as `input_syntax` for the side being read. Findings carry positions and ids
 * only, never source text.
 */
export function comparePatchDetectors(baseline: string, patched: string): PatchDetectorReport {
  let side: Side = 'baseline';
  const refusals: Refusal[] = [];
  try {
    return withinBudget(() =>
      compareSides(baseline, patched, refusals, (reading) => {
        side = reading;
      }),
    );
  } catch {
    resetParser();
    return refusalReport([...refusals, { source: side, rule: 'input_syntax' }]);
  }
}

function compareSides(
  baseline: string,
  patched: string,
  refusals: Refusal[],
  reading: (side: Side) => void,
): PatchDetectorReport {
  const base = parseScript(baseline);
  if (!base.ok) {
    refusals.push({ source: 'baseline', rule: base.rule });
    reading('patched');
    const patch = parseScript(patched);
    if (!patch.ok) refusals.push({ source: 'patched', rule: patch.rule });
    return refusalReport(refusals);
  }
  reading('patched');
  const patch = parseScript(patched);
  if (!patch.ok) return refusalReport([{ source: 'patched', rule: patch.rule }]);
  return compareParsed(base.source, patch.source, reading);
}

/** The two baseline checks over sources already parsed; the caller sets the time budget. */
export function compareParsed(
  baseline: ts.SourceFile,
  patched: ts.SourceFile,
  reading: (side: Side) => void = () => {},
): PatchDetectorReport {
  const table = new ContextTable();
  reading('baseline');
  const baseSites = collectAssertions(baseline, table);
  reading('patched');
  const patchedSites = collectAssertions(patched, table);
  return pairReport(baseSites, patchedSites, baseline);
}
