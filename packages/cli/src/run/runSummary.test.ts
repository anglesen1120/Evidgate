import { describe, expect, it } from 'vitest';

import { countRun, formatRunReport } from './runSummary.js';

import type { RunReport } from './runSummary.js';

const keyA = 'a'.repeat(64);
const keyB = 'b'.repeat(64);

function finished(
  key: string,
  attemptNo: number,
  status: string,
  artifactIds: readonly string[] = [],
): string {
  return JSON.stringify({
    type: 'test.finished',
    execution_key: key,
    attempt_no: attemptNo,
    status,
    artifact_ids: artifactIds,
  });
}

async function* spool(lines: readonly string[]): AsyncGenerator<{ line: string }> {
  for (const line of lines) yield await Promise.resolve({ line });
}

describe('countRun', () => {
  it('CountRun_FailedThenPassedRetry_CountsOnePassedTest', async () => {
    const counts = await countRun(
      spool([finished(keyA, 1, 'failed'), finished(keyA, 2, 'passed')]),
    );

    expect(counts).toMatchObject({ tests: 1, passed: 1, failed: 0, events: 2 });
  });

  it('CountRun_PassedThenFailedRetry_CountsOneFailedTest', async () => {
    const counts = await countRun(
      spool([finished(keyA, 1, 'passed'), finished(keyA, 2, 'failed')]),
    );

    expect(counts).toMatchObject({ tests: 1, passed: 0, failed: 1 });
  });

  it('CountRun_LaterAttemptSpooledFirst_StillDecidesByAttemptNumber', async () => {
    const counts = await countRun(
      spool([finished(keyA, 2, 'passed'), finished(keyA, 1, 'failed')]),
    );

    expect(counts).toMatchObject({ tests: 1, passed: 1, failed: 0 });
  });

  it.each(['failed', 'timed_out', 'error'])('CountRun_Status_%s_IsFailed', async (status) => {
    const counts = await countRun(spool([finished(keyA, 1, status), finished(keyB, 1, 'passed')]));

    expect(counts).toMatchObject({ tests: 2, passed: 1, failed: 1 });
  });

  it.each(['skipped', 'interrupted', 'constructor', 'toString', ''])(
    'CountRun_Status_%j_IsNeitherPassedNorFailed',
    async (status) => {
      const counts = await countRun(spool([finished(keyA, 1, status)]));

      expect(counts).toMatchObject({ tests: 1, passed: 0, failed: 0 });
    },
  );

  it('CountRun_OtherEventsAndNonObjectLines_CountAsEventsButNotTests', async () => {
    const counts = await countRun(
      spool([
        JSON.stringify({ type: 'test.started', execution_key: keyA, attempt_no: 1 }),
        'null',
        '5',
        JSON.stringify({
          type: 'test.finished',
          execution_key: keyA,
          attempt_no: '1',
          status: 'passed',
        }),
        JSON.stringify({ type: 'test.finished', attempt_no: 1, status: 'passed' }),
        finished(keyB, 1, 'passed'),
      ]),
    );

    expect(counts).toMatchObject({ events: 6, tests: 1, passed: 1, failed: 0 });
  });

  it('CountRun_ArtifactsOfEveryAttempt_AreCountedOnceEach', async () => {
    const counts = await countRun(
      spool([
        finished(keyA, 1, 'failed', ['x1', 'x2']),
        finished(keyA, 2, 'passed', ['x2', 'x3']),
        finished(keyB, 1, 'passed'),
      ]),
    );

    expect(counts.artifacts).toBe(3);
  });

  it('CountRun_NothingSpooled_IsAllZero', async () => {
    expect(await countRun(spool([]))).toEqual({
      events: 0,
      tests: 0,
      passed: 0,
      failed: 0,
      artifacts: 0,
    });
  });
});

describe('formatRunReport', () => {
  const report: RunReport = {
    runId: 'run-1',
    events: 9,
    tests: 4,
    passed: 3,
    failed: 1,
    artifacts: 2,
    duplicates: 0,
    resumed: false,
    selected: 4,
    planned: 4,
  };

  it('FormatRunReport_WholeSuite_TextHasNoSubsetLabel', () => {
    expect(formatRunReport(report, false)).toBe(
      'evidgate: run run-1 tests=4 passed=3 failed=1 events=9 duplicates=0 artifacts=2 ' +
        'origin=local selected=4/4\n',
    );
  });

  it('FormatRunReport_NarrowerSelection_TextSaysSubset', () => {
    const text = formatRunReport({ ...report, selected: 2, planned: 4 }, false);

    expect(text).toContain('selected=2/4 (subset)\n');
  });

  it('FormatRunReport_Resumed_TextSaysSo', () => {
    expect(formatRunReport({ ...report, resumed: true }, false)).toMatch(
      /^evidgate: resumed run run-1 /,
    );
  });

  it.each([
    [4, 4, false],
    [1, 4, true],
  ])('FormatRunReport_Json_Selected%dOf%d_SubsetIs%s', (selected, planned, subset) => {
    const text = formatRunReport({ ...report, selected, planned, duplicates: 2 }, true);

    expect(text.endsWith('\n')).toBe(true);
    expect(JSON.parse(text)).toEqual({
      run_id: 'run-1',
      tests: 4,
      passed: 3,
      failed: 1,
      events: 9,
      duplicates: 2,
      artifacts: 2,
      origin: 'local',
      resumed: false,
      selected,
      planned,
      subset,
    });
  });
});
