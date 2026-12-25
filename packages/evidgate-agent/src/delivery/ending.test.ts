// Every ending the shard contract defines, one table row each: the stopped_by the finalize
// carries, the heartbeat reason, and the priority between a refusal, a setup problem, a limit,
// a runner error, a test failure and the artifact policy.
import { describe, expect, it } from 'vitest';

import { endingOf, type SettledJobResult, type TestOutcome } from './ending.js';

const clean: TestOutcome = { failed: false, unfinished: false };
const failedTest: TestOutcome = { failed: true, unfinished: false };
const unfinishedTest: TestOutcome = { failed: false, unfinished: true };
const finished = (exitCode: number): SettledJobResult => ({ kind: 'finished', exitCode });

interface Row {
  readonly condition: string;
  readonly result: SettledJobResult;
  readonly tests: TestOutcome;
  readonly brokenSpool: boolean;
  readonly violations: number;
  readonly stoppedBy: string | undefined;
  readonly reason: string;
}

const rows: Row[] = [
  {
    condition: 'RefusedJobspecInvalid',
    result: { kind: 'refused', reason: 'jobspec_invalid' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'jobspec_invalid',
  },
  {
    condition: 'RefusedSecretUnavailable',
    result: { kind: 'refused', reason: 'secret_unavailable' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'secret_unavailable',
  },
  {
    condition: 'RefusedOverFailedAndViolations',
    result: { kind: 'refused', reason: 'jobspec_invalid' },
    tests: failedTest,
    brokenSpool: true,
    violations: 2,
    stoppedBy: 'setup_error',
    reason: 'jobspec_invalid',
  },
  {
    condition: 'RunnerError',
    result: { kind: 'runner_error' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'runner_error',
  },
  {
    condition: 'RunnerErrorOverFailedTests',
    result: { kind: 'runner_error' },
    tests: failedTest,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'runner_error',
  },
  {
    condition: 'SetupFailed',
    result: { kind: 'setup_failed', phase: 'install', code: 'install_failed' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'setup_failed',
  },
  {
    condition: 'SetupFailedOverFailedTests',
    result: { kind: 'setup_failed', phase: 'test', code: 'tests_not_started' },
    tests: unfinishedTest,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'setup_failed',
  },
  {
    condition: 'LimitWallClock',
    result: { kind: 'limit', limit: 'wall_clock' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'shard_timeout',
    reason: 'limit_reached',
  },
  {
    condition: 'LimitExecutionTime',
    result: { kind: 'limit', limit: 'execution_time' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'shard_timeout',
    reason: 'limit_reached',
  },
  {
    condition: 'LimitCpuTime',
    result: { kind: 'limit', limit: 'cpu_time' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'shard_timeout',
    reason: 'limit_reached',
  },
  {
    condition: 'LimitMemory',
    result: { kind: 'limit', limit: 'memory' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'limit_reached',
  },
  {
    condition: 'LimitProcesses',
    result: { kind: 'limit', limit: 'processes' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'limit_reached',
  },
  {
    condition: 'LimitWorkspaceSize',
    result: { kind: 'limit', limit: 'workspace_size' },
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'limit_reached',
  },
  {
    condition: 'LimitOverFailedTestsAndBrokenSpool',
    result: { kind: 'limit', limit: 'wall_clock' },
    tests: failedTest,
    brokenSpool: true,
    violations: 1,
    stoppedBy: 'shard_timeout',
    reason: 'limit_reached',
  },
  {
    condition: 'FinishedClean',
    result: finished(0),
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: undefined,
    reason: 'completed',
  },
  {
    condition: 'FinishedFailedTest',
    result: finished(0),
    tests: failedTest,
    brokenSpool: false,
    violations: 0,
    stoppedBy: undefined,
    reason: 'tests_failed',
  },
  {
    condition: 'FinishedUnfinishedTest',
    result: finished(0),
    tests: unfinishedTest,
    brokenSpool: false,
    violations: 0,
    stoppedBy: undefined,
    reason: 'tests_failed',
  },
  {
    condition: 'FinishedExitOneClean',
    result: finished(1),
    tests: clean,
    brokenSpool: false,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'setup_failed',
  },
  {
    condition: 'FinishedExitOneFailedTest',
    result: finished(1),
    tests: failedTest,
    brokenSpool: false,
    violations: 0,
    stoppedBy: undefined,
    reason: 'tests_failed',
  },
  {
    condition: 'FinishedExitOneUnfinishedTest',
    result: finished(1),
    tests: unfinishedTest,
    brokenSpool: false,
    violations: 0,
    stoppedBy: undefined,
    reason: 'tests_failed',
  },
  {
    condition: 'FinishedBrokenSpoolClean',
    result: finished(0),
    tests: clean,
    brokenSpool: true,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'runner_error',
  },
  {
    condition: 'FinishedBrokenSpoolFailedTest',
    result: finished(0),
    tests: failedTest,
    brokenSpool: true,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'runner_error',
  },
  {
    condition: 'FinishedBrokenSpoolExitOne',
    result: finished(1),
    tests: clean,
    brokenSpool: true,
    violations: 0,
    stoppedBy: 'setup_error',
    reason: 'runner_error',
  },
  {
    condition: 'FinishedViolationsClean',
    result: finished(0),
    tests: clean,
    brokenSpool: false,
    violations: 1,
    stoppedBy: undefined,
    reason: 'artifact_policy',
  },
  {
    condition: 'FinishedViolationsFailedTest',
    result: finished(0),
    tests: failedTest,
    brokenSpool: false,
    violations: 1,
    stoppedBy: undefined,
    reason: 'tests_failed',
  },
  {
    condition: 'FinishedViolationsExitOne',
    result: finished(2),
    tests: clean,
    brokenSpool: false,
    violations: 1,
    stoppedBy: 'setup_error',
    reason: 'setup_failed',
  },
];

describe('endingOf', () => {
  it.each(rows)('endingOf: $condition gives reason $reason, stopped_by $stoppedBy', (row) => {
    const ending = endingOf({
      result: row.result,
      tests: row.tests,
      brokenSpool: row.brokenSpool,
      violations: row.violations,
    });
    expect(ending).toEqual({ stoppedBy: row.stoppedBy, reason: row.reason });
  });
});
