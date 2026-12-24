import { describe, expect, it } from 'vitest';

import { comparePatchDetectors } from './compare.js';
import { MAX_SOURCE_BYTES } from './parse.js';
import { REASON_SPEC_VERSION } from './rules.js';

const BASE = `test('example', async ({ page }) => {
  await expect(page.getByRole('heading')).toHaveText('Orders');
});
`;

const ASSERT = "await expect(page.getByRole('heading')).toHaveText('Orders')";

function script(body: string): string {
  return `test('example', async ({ page }) => {\n${body}\n});\n`;
}

function rejecting(baseline: string, patched: string): string[] {
  return comparePatchDetectors(baseline, patched)
    .checks.filter((check) => check.verdict === 'reject')
    .map((check) => check.name);
}

describe('comparePatchDetectors', () => {
  it('reports only the two baseline checks and no top-level verdict', () => {
    const report = comparePatchDetectors(BASE, BASE);
    expect(report.checks.map((check) => check.name)).toEqual([
      'assertion_removed',
      'assertion_weakened',
    ]);
    expect('verdict' in report).toBe(false);
    expect('reason_code' in report).toBe(false);
    expect(report.reason_spec_version).toBe(REASON_SPEC_VERSION);
    expect(report.findings).toEqual([]);
  });

  describe('weakenings', () => {
    const weakenings: readonly [string, string, string][] = [
      [
        'matcher changed to a weaker one',
        script("await expect(page.getByRole('heading')).toContainText('Orders');"),
        'assertion_weakened',
      ],
      [
        'soft added',
        script("await expect.soft(page.getByRole('heading')).toHaveText('Orders');"),
        'assertion_weakened',
      ],
      [
        'not added',
        script("await expect(page.getByRole('heading')).not.toHaveText('Orders');"),
        'assertion_weakened',
      ],
      [
        'poll added',
        script(
          "await expect.poll(async () => page.getByRole('heading').textContent()).toHaveText('Orders');",
        ),
        'assertion_weakened',
      ],
      [
        'await dropped',
        script("expect(page.getByRole('heading')).toHaveText('Orders');"),
        'assertion_weakened',
      ],
      ['moved into an if branch', script(`if (ready) {\n${ASSERT};\n}`), 'assertion_weakened'],
      [
        'moved into an else branch',
        script(`if (ready) {} else {\n${ASSERT};\n}`),
        'assertion_weakened',
      ],
      [
        'moved into a loop',
        script(`for (const item of items) {\n${ASSERT};\n}`),
        'assertion_weakened',
      ],
      ['moved into a try block', script(`try {\n${ASSERT};\n} finally {}`), 'assertion_weakened'],
      ['moved into a catch block', script(`try {} catch {\n${ASSERT};\n}`), 'assertion_weakened'],
      [
        'moved into a finally block',
        script(`try {} finally {\n${ASSERT};\n}`),
        'assertion_weakened',
      ],
      ['moved into a conditional', script(`ready ? ${ASSERT} : undefined;`), 'assertion_weakened'],
      ['moved into a logical operator', script(`ready && ${ASSERT};`), 'assertion_weakened'],
      [
        'moved into another function',
        script(`const check = async () => {\n${ASSERT};\n};\nawait check();`),
        'assertion_weakened',
      ],
      ['return added before it', script(`if (ready) return;\n${ASSERT};`), 'assertion_weakened'],
      [
        'break added before it',
        script(`for (const item of items) {\nif (item) break;\n${ASSERT};\n}`),
        'assertion_weakened',
      ],
      [
        'continue added before it',
        script(`for (const item of items) {\nif (item) continue;\n${ASSERT};\n}`),
        'assertion_weakened',
      ],
      [
        'expected value changed',
        script("await expect(page.getByRole('heading')).toHaveText('Orders ');"),
        'assertion_weakened',
      ],
      [
        'timeout option added',
        script("await expect(page.getByRole('heading')).toHaveText('Orders', { timeout: 5000 });"),
        'assertion_weakened',
      ],
      [
        'expect message added',
        script("await expect(page.getByRole('heading'), 'note').toHaveText('Orders');"),
        'assertion_weakened',
      ],
      [
        'return dropped from arrow body',
        "test('example', () => {\n  expect(locator).toHaveText('a');\n});\n",
        'assertion_weakened',
      ],
    ];

    it.each(weakenings)('flags %s as the listed check', (_label, patched, expected) => {
      const baseline = patched.startsWith("test('example', () => {")
        ? "test('example', () => expect(locator).toHaveText('a'));\n"
        : BASE;
      const report = comparePatchDetectors(baseline, patched);
      const fired = report.checks.filter((check) => check.verdict === 'reject');
      expect(fired.map((check) => check.name)).toEqual([expected]);
      expect(report.reason_code).toBe(expected);
      expect(report.findings).toHaveLength(1);
      expect(report.findings[0]?.source).toBe('baseline');
    });
  });

  describe('removals', () => {
    it('flags a deleted assertion as assertion_removed', () => {
      const report = comparePatchDetectors(
        BASE,
        script("await page.goto('https://app.example.test');"),
      );
      expect(
        report.checks.filter((check) => check.verdict === 'reject').map((c) => c.name),
      ).toEqual(['assertion_removed']);
      expect(report.findings).toHaveLength(1);
      expect(report.findings[0]?.rule_id).toBe('assertion_removed');
      expect(report.findings[0]?.line).toBe(2);
      expect(report.findings[0]?.column).toBe(9);
    });

    it('splits unmatched assertions into removed and weakened by how short the patch is', () => {
      const baseline = script(
        "await expect(locator).toHaveText('a');\nawait expect(locator).toHaveText('b');\nawait expect(locator).toHaveText('c');",
      );
      const patched = script(
        "await expect(locator).toHaveText('a');\nawait expect(locator).toHaveText('x');",
      );
      const report = comparePatchDetectors(baseline, patched);
      expect(
        report.checks.filter((check) => check.verdict === 'reject').map((c) => c.name),
      ).toEqual(['assertion_removed', 'assertion_weakened']);
      expect(report.findings.map((finding) => finding.rule_id)).toEqual([
        'assertion_weakened',
        'assertion_removed',
      ]);
      expect(report.reason_code).toBe('assertion_weakened');
    });

    it('caps findings at 100 while still reporting the check', () => {
      const lines = Array.from(
        { length: 150 },
        (_, index) => `await expect(locator).toHaveText('item-${index}');`,
      ).join('\n');
      const report = comparePatchDetectors(script(lines), script(''));
      expect(report.findings).toHaveLength(100);
      expect(report.checks.find((check) => check.name === 'assertion_removed')?.verdict).toBe(
        'reject',
      );
      expect(report.checks.find((check) => check.name === 'assertion_weakened')?.verdict).toBe(
        'accept',
      );
    });
  });

  describe('accepted pairs', () => {
    it('accepts a changed subject locator', () => {
      const patched = script(
        "await expect(page.getByTestId('orders-heading')).toHaveText('Orders');",
      );
      expect(rejecting(BASE, patched)).toEqual([]);
    });

    it('accepts an added assertion', () => {
      const patched = script(`${ASSERT};\nawait expect(page.getByRole('table')).toBeVisible();`);
      expect(rejecting(BASE, patched)).toEqual([]);
    });

    it('accepts quote, whitespace and comment changes', () => {
      const patched = script(
        '// why this waits\nawait expect( page.getByRole(\'heading\') ).toHaveText( "Orders" , { timeout : 5000 } );',
      );
      const baseline = script(
        "await expect(page.getByRole('heading')).toHaveText('Orders', {timeout: 5000});",
      );
      expect(rejecting(baseline, patched)).toEqual([]);
    });

    it('accepts an assertion moved from the test body into a test.step', () => {
      const patched = script(`await test.step('check heading', async () => {\n${ASSERT};\n});`);
      expect(rejecting(BASE, patched)).toEqual([]);
    });

    it('accepts reordered assertions', () => {
      const baseline = script(
        "await expect(locator).toHaveText('a');\nawait expect(locator).toBeVisible();",
      );
      const patched = script(
        "await expect(locator).toBeVisible();\nawait expect(locator).toHaveText('a');",
      );
      expect(rejecting(baseline, patched)).toEqual([]);
    });

    it('accepts an identical deep concat argument without overflowing', () => {
      const sum = Array.from({ length: 5000 }, () => "'x'").join(' + ');
      const source = script(`await expect(locator).toHaveText('a' + ${sum});`);
      expect(rejecting(source, source)).toEqual([]);
    });
  });

  describe('refused input', () => {
    it('refuses an oversized baseline as input_size and names the side', () => {
      const report = comparePatchDetectors('a'.repeat(MAX_SOURCE_BYTES + 1), BASE);
      expect(report.checks).toEqual([
        { name: 'input_size', verdict: 'reject', reason_code: 'patch_too_large' },
      ]);
      expect(report.reason_code).toBe('patch_too_large');
      expect(report.findings).toHaveLength(1);
      expect(report.findings[0]?.source).toBe('baseline');
      expect(report.findings[0]?.rule_id).toBe('input_size');
    });

    it('refuses a syntax error in the baseline as input_syntax', () => {
      const report = comparePatchDetectors('test(', BASE);
      expect(report.checks).toEqual([
        { name: 'input_syntax', verdict: 'reject', reason_code: 'input_invalid' },
      ]);
      expect(report.findings[0]?.source).toBe('baseline');
      expect(report.findings[0]?.rule_id).toBe('input_syntax');
    });

    it('refuses a syntax error in the patched script and names it', () => {
      const report = comparePatchDetectors(BASE, 'test(');
      expect(report.checks).toEqual([
        { name: 'input_syntax', verdict: 'reject', reason_code: 'input_invalid' },
      ]);
      expect(report.findings.map((finding) => [finding.rule_id, finding.source])).toEqual([
        ['input_syntax', 'patched'],
      ]);
      expect(report.reason_code).toBe('input_invalid');
    });

    it('refuses both sides with one finding per side', () => {
      const report = comparePatchDetectors('a'.repeat(MAX_SOURCE_BYTES + 1), 'test(');
      expect(report.checks.map((check) => check.name)).toEqual(['input_size', 'input_syntax']);
      expect(report.checks.every((check) => check.verdict === 'reject')).toBe(true);
      expect(report.findings.map((finding) => finding.source)).toEqual(['baseline', 'patched']);
    });

    it('never reports a clean result for refused input', () => {
      const report = comparePatchDetectors('test(', BASE);
      expect(report.findings.length).toBeGreaterThan(0);
      expect(report.checks.some((check) => check.verdict === 'reject')).toBe(true);
    });
  });

  it('carries no source text in its findings', () => {
    const marker = 'TOP-SECRET-SUBJECT-MARKER';
    const baseline = script(`await expect(locator).toHaveText('${marker}');`);
    const patched = script('await expect(locator).toHaveText("changed");');
    const report = comparePatchDetectors(baseline, patched);
    expect(report.findings).toHaveLength(1);
    expect(JSON.stringify(report.findings)).not.toContain(marker);
    expect(JSON.stringify(report.findings)).not.toContain('changed');
    expect(Object.keys(report.findings[0] ?? {}).sort()).toEqual([
      'column',
      'line',
      'reason_code',
      'rule_id',
      'source',
      'verdict',
    ]);
  });
});
