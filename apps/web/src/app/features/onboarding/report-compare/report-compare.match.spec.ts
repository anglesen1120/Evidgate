import { matchesReport } from './report-compare.match';
import { verdictOf } from './report-compare.copy';
import { comparison, fromWire } from './report-compare.test-support';

describe('report match', () => {
  it('confirms a mapped report whose declared counts all equal the observed ones', () => {
    const report = comparison();
    expect(matchesReport(report)).toBe(true);
    expect(verdictOf(report).tone).toBe('success');
  });

  it('refuses a match when the outcome is not mapped', () => {
    for (const status of ['partial', 'malformed', 'unsupported'] as const) {
      const report = comparison({}, { status });
      expect(matchesReport(report)).toBe(false);
      expect(verdictOf(report).tone).not.toBe('success');
    }
  });

  it('refuses a match when any code is present, as a word or as a count', () => {
    expect(matchesReport(comparison({ discrepancies: ['unmapped_case'] }))).toBe(false);
    expect(
      matchesReport(fromWire({ discrepancy_counts: [{ code: 'later_code', count: 1 }] })),
    ).toBe(false);
  });

  it('refuses a match when a declared count is absent', () => {
    for (const absent of [
      'declared_tests',
      'declared_failures',
      'declared_errors',
      'declared_skipped',
    ] as const) {
      expect(matchesReport(comparison({}, { [absent]: null }))).toBe(false);
    }
  });

  it('refuses a match when a declared count differs from the observed one', () => {
    expect(matchesReport(comparison({}, { declared_tests: 3 }))).toBe(false);
    expect(matchesReport(comparison({}, { declared_failures: 0 }))).toBe(false);
    expect(matchesReport(comparison({}, { declared_errors: 1 }))).toBe(false);
    expect(matchesReport(comparison({}, { declared_skipped: 1 }))).toBe(false);
  });
});
