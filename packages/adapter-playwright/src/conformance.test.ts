// The adapter half of the golden corpus: every fixtures/playwright-reporter case runs through
// the real reporter and must give exactly its expected.json, with no network and no server.
import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import {
  adapterCases,
  CORPUS_ROOT,
  diffCase,
  PACKAGE_DIR,
  PRODUCER_KEY,
  readCase,
  readSpool,
  runCase,
} from './conformance.testing.js';
import type { ConformanceResult } from './conformance.testing.js';

const tscBin = createRequire(import.meta.url).resolve('typescript/bin/tsc');
const cases = adapterCases(CORPUS_ROOT);
const work = mkdtempSync(join(tmpdir(), 'evidgate-conformance-'));

beforeAll(() => {
  // The case projects load the reporter by package name, so its compiled entry must be current.
  execFileSync(process.execPath, [tscBin, '-b'], { cwd: PACKAGE_DIR, stdio: 'pipe' });
}, 120_000);

afterAll(() => {
  rmSync(work, { recursive: true, force: true });
});

describe('golden corpus: Playwright adapter cases', () => {
  it('finds the single run and the shard set', () => {
    expect(cases.map((testCase) => testCase.name)).toEqual(
      expect.arrayContaining([`${PRODUCER_KEY}/ci-run`, `${PRODUCER_KEY}/ci-shards`]),
    );
  });

  it.each(cases)(
    '$name gives exactly its expected events',
    (testCase) => {
      const observed = runCase(testCase, mkdtempSync(join(work, 'case-')));

      expect(diffCase(testCase.name, testCase.expected, observed)).toEqual([]);
    },
    60_000,
  );
});

const event = {
  producer_id: 'shard-1',
  sequence: 4,
  case_key: 'case-a',
  raw_status: 'failed',
  normalised_status: 'failed',
};
const expected: ConformanceResult = {
  raw_report_status: 'parsed',
  declared_count: 1,
  events: [event],
};

describe('golden corpus: what turns a case red', () => {
  it('a flipped status names the case, the event and both fields', () => {
    const observed = {
      ...expected,
      events: [{ ...event, raw_status: 'passed', normalised_status: 'passed' }],
    };

    expect(diffCase('p/c', expected, observed)).toEqual([
      'p/c: event shard-1#4 field raw_status expected=failed observed=passed',
      'p/c: event shard-1#4 field normalised_status expected=failed observed=passed',
    ]);
  });

  it('a missing event and an extra one are both named', () => {
    const observed = { ...expected, events: [{ ...event, sequence: 5 }] };

    expect(diffCase('p/c', expected, observed)).toEqual([
      'p/c: event shard-1#4 field event expected=case-a observed=missing',
      'p/c: event shard-1#5 field event expected=none observed=case-a',
    ]);
  });

  it('a case without expected.json is refused by name', () => {
    const source = join(CORPUS_ROOT, PRODUCER_KEY, 'ci-run');
    const copy = join(work, 'no-expected');
    cpSync(source, copy, { recursive: true });
    rmSync(join(copy, 'expected.json'));

    expect(() => readCase('ci-run', copy)).toThrow(`${PRODUCER_KEY}/ci-run: `);
    expect(() => readCase('ci-run', copy)).toThrow('expected.json is missing');
  });

  it('a case no runner claims is refused, not skipped', () => {
    const copy = join(work, 'unowned');
    mkdirSync(copy);
    writeFileSync(join(copy, 'case.json'), '{}');

    expect(() => readCase('unowned', copy)).toThrow('must name runner "adapter-playwright"');
  });

  it('a gap in a producer sequence is refused', () => {
    const runDir = join(work, 'gap');
    mkdirSync(join(runDir, 'shard-1'), { recursive: true });
    writeFileSync(
      join(runDir, 'shard-1', '000001.jsonl'),
      `${JSON.stringify({ producer_id: 'shard-1', sequence: 2, type: 'run.log' })}\n`,
    );

    expect(() => readSpool(runDir)).toThrow('shard-1: envelope 1 carries shard-1/2');
  });
});
