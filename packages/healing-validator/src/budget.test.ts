import { describe, expect, it, vi } from 'vitest';

import { withinBudget } from './budget.js';
import { comparePatchDetectors } from './compare.js';
import { inStep } from './grammar.testing.js';
import { lintScript } from './lint.js';

import type * as Budget from './budget.js';

// The entry points run under a two-second budget here, so that reaching it does not take long.
vi.mock('./budget.js', async (importOriginal) => {
  const real = await importOriginal<typeof Budget>();
  return { ...real, withinBudget: <T>(work: () => T): T => real.withinBudget(work, 2_000) };
});

// Shapes the pre-scan lets through, on which the parser or the scanner does not come back.
const stalling: readonly (readonly [string, string])[] = [
  ['nested async element accesses', `${'async['.repeat(60)}1${']'.repeat(60)};`],
  ['nested async function assignments', `${'x=async function(){'.repeat(60)}${'}'.repeat(60)}`],
  ['nested infer constraints', `let x: ${'[infer A extends '.repeat(60)}1${' ?1:1]'.repeat(60)};`],
  ['a very long octal bigint', `0o${'7'.repeat(1_000_000)}n;`],
];

const accepted = inStep('await page.getByTestId("a").click();');

describe('the time budget', () => {
  it.each(stalling)('%s_Linted_IsRefusedAndTheNextScriptIsStillJudged', (_name, source) => {
    expect(lintScript(source).reason_code).toBe('input_invalid');
    expect(lintScript(accepted).verdict).toBe('accept');
  });

  it('StallingPatch_Compared_IsRefusedForThatSide', () => {
    const report = comparePatchDetectors(accepted, `${'async['.repeat(60)}1${']'.repeat(60)};`);
    expect(report.findings).toMatchObject([{ source: 'patched', rule_id: 'input_syntax' }]);
    expect(comparePatchDetectors(accepted, accepted).findings).toEqual([]);
  });

  it('StallingPatchBehindARefusedBaseline_Compared_ReportsBothSides', () => {
    const report = comparePatchDetectors('', `${'async['.repeat(60)}1${']'.repeat(60)};`);
    expect(report.findings).toMatchObject([
      { source: 'baseline', rule_id: 'input_syntax' },
      { source: 'patched', rule_id: 'input_syntax' },
    ]);
  });

  it('WorkPastTheBudget_Run_IsStopped', () => {
    expect(() =>
      withinBudget(() => {
        for (;;) {
          // Never returns on its own.
        }
      }),
    ).toThrow(/timed out/);
  });
});
