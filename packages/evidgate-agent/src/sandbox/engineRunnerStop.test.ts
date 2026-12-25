// How a job stops: the caller's abort, the execution time and the wall clock read from the clock,
// the limits read from the cgroup counters, and what each step's end state means.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { eventually } from '../agentFixture.testing.js';
import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';
import { useScratchDirectory, type ScratchDirectory } from '../scratchDirectory.testing.js';

import { engineFixture, jobId, jobPlan, type EngineFixture } from './engineFixture.testing.js';
import type { EngineResult } from './types.js';

const testName = `evidgate-${jobId}-test`;
const proxyTestName = `evidgate-${jobId}-proxy-test`;

describe('createEngineRunner stops and limits', () => {
  const scratch: ScratchDirectory = useScratchDirectory();
  let clock: FakeClock;
  let fixture: EngineFixture;

  beforeEach(async () => {
    clock = createFakeClock();
    fixture = await engineFixture({ base: scratch.path(), clock });
  });

  afterEach(() => {
    clock.dispose();
  });

  async function holdAtTest(step: 'checkout' | 'install' | 'test', extra = {}): Promise<void> {
    fixture.fake.steps[step] = { hold: true, ...extra };
    await fixture.cgroups();
    clock.setBusy(() => true);
  }

  describe('abort', () => {
    it('EngineRunner_AbortedBeforeStart_ReturnsAbortedWithoutCreatingAnything', async () => {
      const controller = new AbortController();
      controller.abort();
      const result = await fixture.run({ signal: controller.signal });
      expect(result).toEqual({ kind: 'aborted' });
      expect(fixture.fake.calls.some((args) => args[0] === 'create' || args[0] === 'start')).toBe(
        false,
      );
      expect(fixture.fake.calls.some((args) => args[0] === 'network' && args[1] === 'create')).toBe(
        false,
      );
    });

    it('EngineRunner_AbortedDuringTestStep_KillsWaitsRemovesThenRemovesProxy', async () => {
      await holdAtTest('test');
      const controller = new AbortController();
      const running = fixture.run({ signal: controller.signal });
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      const before = fixture.fake.calls.length;
      controller.abort();
      expect(await running).toEqual({ kind: 'aborted' });
      expect(fixture.fake.signals).toEqual([`TERM ${testName}`]);
      expect(fixture.fake.calls.slice(before, before + 4)).toEqual([
        ['kill', '--signal', 'TERM', testName],
        ['wait', testName],
        ['rm', '-f', '-v', testName],
        ['rm', '-f', '-v', proxyTestName],
      ]);
      expect(fixture.fake.containers.size).toBe(0);
      expect(fixture.fake.networks.size).toBe(0);
    });

    it('EngineRunner_ContainerIgnoresTerm_IsKilledAfterTheGraceWait', async () => {
      await holdAtTest('test', { ignoreTerm: true });
      const controller = new AbortController();
      const running = fixture.run({ signal: controller.signal });
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      const before = fixture.fake.calls.length;
      controller.abort();
      expect(await running).toEqual({ kind: 'aborted' });
      expect(fixture.fake.signals).toEqual([`TERM ${testName}`, `KILL ${testName}`]);
      expect(fixture.fake.calls.slice(before, before + 5)).toEqual([
        ['kill', '--signal', 'TERM', testName],
        ['wait', testName],
        ['kill', '--signal', 'KILL', testName],
        ['rm', '-f', '-v', testName],
        ['rm', '-f', '-v', proxyTestName],
      ]);
    });
  });

  describe('clock limits', () => {
    it('EngineRunner_ExecutionTimeElapses_StopsWithExecutionTime', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        plan: jobPlan({ executionTimeoutS: 1, limits: { memoryMb: 1024, wallClockS: 600 } }),
      });
      await holdAtTest('test');
      const running = fixture.run();
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      clock.jump(1000);
      expect(await running).toEqual({ kind: 'limit', limit: 'execution_time' });
      expect(fixture.fake.signals).toEqual([`TERM ${testName}`]);
    });

    it('EngineRunner_WallClockElapses_StopsWithWallClock', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        plan: jobPlan({ limits: { memoryMb: 1024, wallClockS: 1 } }),
      });
      await holdAtTest('test');
      const running = fixture.run();
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      clock.jump(1000);
      expect(await running).toEqual({ kind: 'limit', limit: 'wall_clock' });
    });

    it('EngineRunner_WallClockSpentByEarlierStep_IsNotGivenToTheNextStep', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        plan: jobPlan({ limits: { memoryMb: 1024, wallClockS: 10 } }),
      });
      fixture.fake.steps.checkout = { exitCode: 0, onStart: () => clock.jump(6000) };
      fixture.fake.steps.install = { hold: true, onStart: () => clock.jump(4000) };
      await fixture.cgroups();
      clock.setBusy(() => true);
      const running = fixture.run();
      await eventually(
        () => fixture.fake.attached.includes('install'),
        'the install step to start',
      );
      expect(await running).toEqual({ kind: 'limit', limit: 'wall_clock' });
      expect(fixture.fake.attached).toEqual(['checkout', 'install']);
    });
  });

  describe('cgroup limits', () => {
    it('EngineRunner_CpuCounterOverBudget_StopsWithCpuTime', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        plan: jobPlan({ limits: { memoryMb: 1024, wallClockS: 60, cpuMs: 1 } }),
      });
      fixture.fake.steps.test = { hold: true };
      await fixture.cgroups({ cpuUsec: 5_000_000 });
      clock.setBusy(() => true);
      const running = fixture.run();
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      clock.jump(250);
      expect(await running).toEqual({ kind: 'limit', limit: 'cpu_time' });
    });

    it('EngineRunner_PidsRefused_StopsWithProcesses', async () => {
      fixture.fake.steps.test = { hold: true };
      await fixture.cgroups({ pidsRefused: 1 });
      clock.setBusy(() => true);
      const running = fixture.run();
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      clock.jump(250);
      expect(await running).toEqual({ kind: 'limit', limit: 'processes' });
    });

    it('EngineRunner_OomKillsCounter_StopsWithMemory', async () => {
      fixture.fake.steps.test = { hold: true };
      await fixture.cgroups({ oomKills: 1 });
      clock.setBusy(() => true);
      const running = fixture.run();
      await eventually(() => fixture.fake.attached.includes('test'), 'the test step to start');
      clock.jump(250);
      expect(await running).toEqual({ kind: 'limit', limit: 'memory' });
    });

    it('EngineRunner_CgroupCountersUnreadable_ReportsLimitsUnreadable', async () => {
      const missing = `${scratch.path()}/absent`;
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        host: { roots: { proc: `${missing}/proc`, cgroup: `${missing}/cgroup` } },
      });
      fixture.fake.steps.test = { hold: true };
      const running = fixture.run();
      expect(await running).toEqual({
        kind: 'setup_failed',
        phase: 'test',
        code: 'limits_unreadable',
      });
    });
  });

  describe('end state', () => {
    it('EngineRunner_OomKilledContainer_ReportsLimitMemory', async () => {
      fixture.fake.steps.test = { exitCode: 137, oomKilled: true };
      expect(await fixture.run()).toEqual({ kind: 'limit', limit: 'memory' });
    });

    it('EngineRunner_ContainerNeverRan_ReportsStartFailedNotEmptyFinish', async () => {
      fixture.fake.steps.test = { neverRan: true };
      expect(await fixture.run()).toEqual({
        kind: 'setup_failed',
        phase: 'test',
        code: 'start_failed',
      });
      expect(fixture.fake.attached).toEqual(['checkout', 'install', 'test']);
    });

    it('EngineRunner_AttachedCommandMissesExit_ReadsExitCodeFromWaitAndInspect', async () => {
      fixture.fake.steps.test = { exitsOnWait: 7 };
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 7 });
      expect(fixture.fake.calls).toContainEqual(['wait', testName]);
    });

    it('EngineRunner_ContainerOutlivesTheAttachedCommand_StaysUnderTheWallClock', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        plan: jobPlan({ limits: { memoryMb: 1024, wallClockS: 1 } }),
      });
      fixture.fake.steps.test = { exitsOnWait: 0 };
      const run = fixture.fake.run.bind(fixture.fake);
      let waiting = false;
      // The `wait` after the attached command never answers; only the stop ends it.
      fixture.fake.run = (args, options) => {
        if (args[0] !== 'wait' || options?.timeoutMs !== undefined) {
          return run(args, options);
        }
        waiting = true;
        return new Promise((resolve) => {
          options?.signal?.addEventListener('abort', () => resolve({ code: -1, stdout: '' }));
        });
      };
      await fixture.cgroups();
      clock.setBusy(() => true);
      const running = fixture.run();
      await eventually(() => waiting, 'the wait for the container');
      clock.jump(1000);
      expect(await running).toEqual({ kind: 'limit', limit: 'wall_clock' });
    });

    it('EngineRunner_TestStepExitCode_PassesThroughAsFinished', async () => {
      fixture.fake.steps.test = { exitCode: 3 };
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 3 });
    });

    it('EngineRunner_TestStepPlaywrightMissing_ReportsSetupFailed', async () => {
      fixture.fake.steps.test = { exitCode: 74 };
      expect(await fixture.run()).toEqual({
        kind: 'setup_failed',
        phase: 'test',
        code: 'playwright_missing',
      });
    });
  });

  describe('setup failures by exit code', () => {
    async function checkoutFails(code: number, output = ''): Promise<EngineResult> {
      fixture.fake.steps.checkout = { exitCode: code, output };
      return fixture.run();
    }

    it('EngineRunner_CheckoutFetchFailed_ReportsFetchFailedAndSkipsLaterSteps', async () => {
      expect(await checkoutFails(68)).toEqual({
        kind: 'setup_failed',
        phase: 'checkout',
        code: 'fetch_failed',
      });
      expect(fixture.fake.attached).toEqual(['checkout']);
      expect(fixture.logs).toContainEqual({
        event: 'sandbox_setup_failed',
        fields: { job_id: jobId, code: 'fetch_failed' },
      });
    });

    it('EngineRunner_CheckoutExitCodes_MapToTheirPhasesAndCodes', async () => {
      const cases: readonly [number, string, string][] = [
        [69, 'checkout', 'checkout_failed'],
        [70, 'checkout', 'commit_mismatch'],
      ];
      for (const [code, phase, name] of cases) {
        fixture = await engineFixture({ base: scratch.path(), clock });
        expect(await checkoutFails(code)).toEqual({ kind: 'setup_failed', phase, code: name });
      }
      fixture = await engineFixture({ base: scratch.path(), clock });
      expect(await checkoutFails(42)).toEqual({
        kind: 'setup_failed',
        phase: 'checkout',
        code: 'step_failed',
      });
    });

    it('EngineRunner_EngineVersionMismatch_ReportsExpectedAndFoundVersions', async () => {
      fixture.fake.steps.checkout = { exitCode: 67, output: '1.40.0' };
      expect(await fixture.run()).toEqual({
        kind: 'setup_failed',
        phase: 'engine',
        code: 'engine_version_mismatch',
        versions: { expected: '1.56.1', found: '1.40.0' },
      });
    });

    it('EngineRunner_VersionOutputNotVersionShaped_ReportsFoundUnreadable', async () => {
      fixture.fake.steps.install = { exitCode: 75, output: '<script>alert(1)</script>' };
      expect(await fixture.run()).toEqual({
        kind: 'setup_failed',
        phase: 'engine',
        code: 'engine_version_mismatch',
        versions: { expected: '1.56.1', found: 'unreadable' },
      });
    });

    it('EngineRunner_InstallExitCodes_MapToTheirPhasesAndCodes', async () => {
      const cases: readonly [number, string][] = [
        [71, 'directory_missing'],
        [72, 'lock_file_missing'],
        [73, 'install_failed'],
        [74, 'playwright_missing'],
      ];
      for (const [code, expected] of cases) {
        fixture = await engineFixture({ base: scratch.path(), clock });
        fixture.fake.steps.install = { exitCode: code };
        expect(await fixture.run()).toEqual({
          kind: 'setup_failed',
          phase: 'install',
          code: expected,
        });
      }
      fixture = await engineFixture({ base: scratch.path(), clock });
      fixture.fake.steps.install = { exitCode: 99 };
      expect(await fixture.run()).toEqual({
        kind: 'setup_failed',
        phase: 'install',
        code: 'step_failed',
      });
    });
  });
});
