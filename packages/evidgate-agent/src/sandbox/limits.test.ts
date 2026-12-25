import { mkdir, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { deferred, eventually } from '../agentFixture.testing.js';
import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';
import { useScratchDirectory, type ScratchDirectory } from '../scratchDirectory.testing.js';

import { readUsage, stopContainer, watchStep, type Breach, type CgroupRoots } from './limits.js';
import {
  createRecordingRuntime,
  type Answer,
  type RecordingRuntime,
} from './recordingRuntime.testing.js';
import type { ContainerRuntime } from './types.js';

const pid = 4242;
const groupPath = '/system.slice/job-1.scope';

async function put(root: string, relative: string, content: string): Promise<void> {
  const target = join(root, relative);
  await mkdir(dirname(target), { recursive: true });
  await writeFile(target, content);
}

interface CounterValues {
  readonly cpuUsec?: number;
  readonly pidsRefused?: number;
  readonly oomKills?: number;
}

describe('cgroup usage and the step watch', () => {
  const scratch: ScratchDirectory = useScratchDirectory();
  let clock: FakeClock;

  beforeEach(() => {
    clock = createFakeClock();
  });

  afterEach(() => {
    clock.dispose();
  });

  function makeRoots(): CgroupRoots {
    const base = scratch.path();
    return { proc: join(base, 'proc'), cgroup: join(base, 'cgroup') };
  }

  async function writeMembership(roots: CgroupRoots, membership: string): Promise<void> {
    await put(roots.proc, `${pid}/cgroup`, membership);
  }

  async function writeCounters(
    roots: CgroupRoots,
    group: string,
    values: CounterValues = {},
  ): Promise<void> {
    const relative = `.${group}`;
    await put(roots.cgroup, `${relative}/cpu.stat`, `usage_usec ${values.cpuUsec ?? 1000}\n`);
    await put(roots.cgroup, `${relative}/pids.events`, `max ${values.pidsRefused ?? 0}\n`);
    await put(
      roots.cgroup,
      `${relative}/memory.events`,
      `low 0\nhigh 0\nmax 0\noom 0\noom_kill ${values.oomKills ?? 0}\n`,
    );
  }

  async function writeGroup(roots: CgroupRoots, values: CounterValues = {}): Promise<void> {
    await writeMembership(roots, `0::${groupPath}\n`);
    await writeCounters(roots, groupPath, values);
  }

  function inspectRuntime(answer?: Answer): RecordingRuntime {
    return createRecordingRuntime((args, index) => {
      if (answer !== undefined) {
        return answer(args, index);
      }
      return args[0] === 'inspect' ? { code: 0, stdout: `${pid}\n` } : { code: 0, stdout: '' };
    });
  }

  describe('readUsage', () => {
    it('readUsage_UnifiedGroupWithCounters_ReturnsTheCounters', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 2500, pidsRefused: 3, oomKills: 2 });
      await expect(readUsage(pid, roots)).resolves.toEqual({
        cpuUsec: 2500,
        pidsRefused: 3,
        oomKills: 2,
      });
    });

    it('readUsage_ProcessGone_ReturnsUndefined', async () => {
      const roots = makeRoots();
      await expect(readUsage(pid, roots)).resolves.toBeUndefined();
    });

    it('readUsage_GroupGone_ReturnsUndefined', async () => {
      const roots = makeRoots();
      await writeMembership(roots, `0::${groupPath}\n`);
      await expect(readUsage(pid, roots)).resolves.toBeUndefined();
    });

    it('readUsage_EmptyMembership_ReturnsUndefined', async () => {
      const roots = makeRoots();
      await writeMembership(roots, '');
      await expect(readUsage(pid, roots)).resolves.toBeUndefined();
    });

    it('readUsage_GroupPathEscapesRoot_Rejects', async () => {
      const roots = makeRoots();
      await writeMembership(roots, '0::/../outside\n');
      await expect(readUsage(pid, roots)).rejects.toThrow();
    });

    it('readUsage_GroupIsRoot_Rejects', async () => {
      const roots = makeRoots();
      await writeMembership(roots, '0::/\n');
      await expect(readUsage(pid, roots)).rejects.toThrow();
    });

    it('readUsage_NoUnifiedLine_Rejects', async () => {
      const roots = makeRoots();
      await writeMembership(roots, '1:name=systemd:/other\n');
      await expect(readUsage(pid, roots)).rejects.toThrow();
    });

    it('readUsage_MalformedCounter_Rejects', async () => {
      const roots = makeRoots();
      await writeMembership(roots, `0::${groupPath}\n`);
      await put(roots.cgroup, `.${groupPath}/cpu.stat`, 'usage_usec not-a-number\n');
      await put(roots.cgroup, `.${groupPath}/pids.events`, 'max 0\n');
      await put(roots.cgroup, `.${groupPath}/memory.events`, 'oom_kill 0\n');
      await expect(readUsage(pid, roots)).rejects.toThrow();
    });

    it('readUsage_MissingCounterKey_Rejects', async () => {
      const roots = makeRoots();
      await writeMembership(roots, `0::${groupPath}\n`);
      await put(roots.cgroup, `.${groupPath}/cpu.stat`, 'other 1\n');
      await put(roots.cgroup, `.${groupPath}/pids.events`, 'max 0\n');
      await put(roots.cgroup, `.${groupPath}/memory.events`, 'oom_kill 0\n');
      await expect(readUsage(pid, roots)).rejects.toThrow();
    });
  });

  describe('stopContainer', () => {
    it('stopContainer_TermIgnored_SendsKillThenRemoves', async () => {
      const runtime = createRecordingRuntime((args) =>
        args[0] === 'wait' ? { code: -1, stdout: '' } : { code: 0, stdout: '' },
      );
      await stopContainer(runtime, 'job', { graceMs: 1500 });
      expect(runtime.calls).toEqual([
        ['kill', '--signal', 'TERM', 'job'],
        ['wait', 'job'],
        ['kill', '--signal', 'KILL', 'job'],
        ['rm', '-f', '-v', 'job'],
      ]);
      expect(runtime.calls).toContainEqual(['kill', '--signal', 'KILL', 'job']);
    });

    it('stopContainer_EndedInGrace_DoesNotKillAndRemoves', async () => {
      const runtime = createRecordingRuntime(() => ({ code: 0, stdout: '' }));
      await stopContainer(runtime, 'job', { graceMs: 1500 });
      expect(runtime.calls).toEqual([
        ['kill', '--signal', 'TERM', 'job'],
        ['wait', 'job'],
        ['rm', '-f', '-v', 'job'],
      ]);
      expect(runtime.calls.some((call) => call.includes('KILL'))).toBe(false);
      expect(runtime.options[1]?.timeoutMs).toBe(1500);
      expect(runtime.options.every((options) => options?.timeoutMs !== undefined)).toBe(true);
    });

    it('stopContainer_AlreadyGone_ResolvesAndStillRemoves', async () => {
      const runtime = createRecordingRuntime(() => ({ code: 1, stdout: '' }));
      await expect(stopContainer(runtime, 'job', { graceMs: 10 })).resolves.toBeUndefined();
      expect(runtime.calls.at(-1)).toEqual(['rm', '-f', '-v', 'job']);
    });

    it('stopContainer_RuntimeRejects_Resolves', async () => {
      const runtime: ContainerRuntime = {
        name: 'docker',
        run: () => Promise.reject(new Error('engine down')),
      };
      await expect(stopContainer(runtime, 'job', { graceMs: 10 })).resolves.toBeUndefined();
    });
  });

  describe('watchStep', () => {
    function watch(
      runtime: ContainerRuntime,
      roots: CgroupRoots,
      overrides: Partial<{
        readonly cpuBudgetUsec: number;
        readonly workspaceBudgetBytes: number;
        readonly measureWorkspace: () => Promise<number>;
        readonly breaches: Breach[];
        readonly signal: AbortSignal;
      }> = {},
    ): Promise<{ readonly cpuUsec: number }> {
      return watchStep({
        runtime,
        container: 'job',
        clock,
        signal: overrides.signal ?? new AbortController().signal,
        cpuBudgetUsec: overrides.cpuBudgetUsec ?? 5000,
        workspaceBudgetBytes: overrides.workspaceBudgetBytes ?? 100,
        measureWorkspace: overrides.measureWorkspace ?? (() => Promise.resolve(0)),
        onBreach: (limit) => {
          overrides.breaches?.push(limit);
        },
        roots,
      });
    }

    it('watchStep_CpuOverBudget_ReportsCpuTimeWithLastUsage', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 6000 });
      const breaches: Breach[] = [];
      const result = await watch(inspectRuntime(), roots, { breaches });
      expect(breaches).toEqual(['cpu_time']);
      expect(result.cpuUsec).toBe(6000);
    });

    it('watchStep_AtCpuBudget_ReportsNothing', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 5000 });
      const breaches: Breach[] = [];
      const controller = new AbortController();
      const runtime = inspectRuntime();
      const running = watch(runtime, roots, { breaches, signal: controller.signal });
      await eventually(() => runtime.calls.length > 0, 'first inspect');
      controller.abort();
      const result = await running;
      expect(breaches).toEqual([]);
      expect(result.cpuUsec).toBe(5000);
    });

    it('watchStep_ProcessRefused_ReportsProcesses', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { pidsRefused: 1 });
      const breaches: Breach[] = [];
      await watch(inspectRuntime(), roots, { breaches });
      expect(breaches).toEqual(['processes']);
    });

    it('watchStep_MemoryKill_ReportsMemory', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { oomKills: 1 });
      const breaches: Breach[] = [];
      await watch(inspectRuntime(), roots, { breaches });
      expect(breaches).toEqual(['memory']);
    });

    it('watchStep_WorkspaceOverBudget_ReportsWorkspaceSize', async () => {
      const roots = makeRoots();
      await writeGroup(roots);
      const breaches: Breach[] = [];
      await watch(inspectRuntime(), roots, {
        breaches,
        measureWorkspace: () => Promise.resolve(101),
      });
      expect(breaches).toEqual(['workspace_size']);
    });

    it('watchStep_WorkspaceMeasureRejects_ReportsWorkspaceSize', async () => {
      const roots = makeRoots();
      await writeGroup(roots);
      const breaches: Breach[] = [];
      await watch(inspectRuntime(), roots, {
        breaches,
        measureWorkspace: () => Promise.reject(new Error('unreadable')),
      });
      expect(breaches).toEqual(['workspace_size']);
    });

    it('watchStep_WorkspaceAtBudget_ReportsNothing', async () => {
      const roots = makeRoots();
      await writeGroup(roots);
      const breaches: Breach[] = [];
      const controller = new AbortController();
      const runtime = inspectRuntime();
      const running = watch(runtime, roots, {
        breaches,
        signal: controller.signal,
        measureWorkspace: () => Promise.resolve(100),
      });
      await eventually(() => runtime.calls.length > 0, 'first inspect');
      controller.abort();
      await running;
      expect(breaches).toEqual([]);
    });

    it('watchStep_ContainerNotStarted_KeepsWaitingUntilRunning', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 6000 });
      let inspects = 0;
      const runtime = createRecordingRuntime((args) => {
        if (args[0] !== 'inspect') {
          return { code: 0, stdout: '' };
        }
        inspects += 1;
        if (inspects === 1) {
          return { code: 1, stdout: '' };
        }
        if (inspects === 2) {
          return { code: 0, stdout: '0\n' };
        }
        return { code: 0, stdout: `${pid}\n` };
      });
      const breaches: Breach[] = [];
      await watch(runtime, roots, { breaches });
      expect(inspects).toBe(3);
      expect(breaches).toEqual(['cpu_time']);
    });

    it('watchStep_InspectKeepsFailing_ReportsUnreadable', async () => {
      const roots = makeRoots();
      const breaches: Breach[] = [];
      const runtime = createRecordingRuntime(() => ({ code: 1, stdout: '' }));
      await watch(runtime, roots, { breaches });
      expect(breaches).toEqual(['unreadable']);
    });

    it('watchStep_CountersUnreadableWhileRunning_ReportsUnreadable', async () => {
      const roots = makeRoots();
      await writeMembership(roots, `0::${groupPath}\n`);
      const breaches: Breach[] = [];
      const runtime = inspectRuntime();
      const result = await watch(runtime, roots, { breaches });
      expect(breaches).toEqual(['unreadable']);
      expect(result.cpuUsec).toBe(0);
      expect(runtime.calls.length).toBeGreaterThanOrEqual(5);
    });

    it('watchStep_AbortEndsWatchAndFinalMeasureCatchesFastWriter', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 1000 });
      const firstMeasure = deferred();
      let measureCalls = 0;
      const breaches: Breach[] = [];
      const controller = new AbortController();
      const runtime = inspectRuntime();
      const running = watch(runtime, roots, {
        breaches,
        signal: controller.signal,
        measureWorkspace: () => {
          measureCalls += 1;
          if (measureCalls === 1) {
            return firstMeasure.promise.then(() => 10);
          }
          return Promise.resolve(101);
        },
      });
      await eventually(() => measureCalls === 1, 'first measurement');
      controller.abort();
      firstMeasure.resolve();
      const result = await running;
      expect(measureCalls).toBe(2);
      expect(breaches).toEqual(['workspace_size']);
      expect(result.cpuUsec).toBe(1000);
    });

    it('watchStep_AbortWithoutBreach_ResolvesWithLastUsage', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 1000 });
      const breaches: Breach[] = [];
      const controller = new AbortController();
      const runtime = inspectRuntime();
      const running = watch(runtime, roots, { breaches, signal: controller.signal });
      await eventually(() => runtime.calls.length > 0, 'first inspect');
      await eventually(() => clock.pending() > 0, 'watch sleeping');
      controller.abort();
      const result = await running;
      expect(breaches).toEqual([]);
      expect(result.cpuUsec).toBe(1000);
    });

    it('watchStep_SlowMeasure_NeverOverlapsMeasurements', async () => {
      const roots = makeRoots();
      await writeGroup(roots);
      const gate = deferred();
      let measureCalls = 0;
      const controller = new AbortController();
      const running = watch(inspectRuntime(), roots, {
        signal: controller.signal,
        measureWorkspace: () => {
          measureCalls += 1;
          if (measureCalls === 1) {
            return gate.promise.then(() => 0);
          }
          return Promise.resolve(0);
        },
      });
      await eventually(() => measureCalls === 1, 'first measurement');
      const start = clock.elapsed();
      await eventually(() => clock.elapsed() >= start + 750, 'several polls');
      expect(measureCalls).toBe(1);
      controller.abort();
      gate.resolve();
      await running;
      expect(measureCalls).toBe(2);
    });

    it('watchStep_MultipleBreaches_ReportsOnlyTheFirst', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 9000, pidsRefused: 2, oomKills: 2 });
      const breaches: Breach[] = [];
      await watch(inspectRuntime(), roots, {
        breaches,
        measureWorkspace: () => Promise.resolve(500),
      });
      expect(breaches).toEqual(['cpu_time']);
    });

    it('watchStep_ReporterThrows_StillResolves', async () => {
      const roots = makeRoots();
      await writeGroup(roots, { cpuUsec: 6000 });
      let calls = 0;
      const result = await watchStep({
        runtime: inspectRuntime(),
        container: 'job',
        clock,
        signal: new AbortController().signal,
        cpuBudgetUsec: 5000,
        workspaceBudgetBytes: 100,
        measureWorkspace: () => Promise.resolve(0),
        onBreach: () => {
          calls += 1;
          throw new Error('reporter failed');
        },
        roots,
      });
      expect(calls).toBe(1);
      expect(result.cpuUsec).toBe(6000);
    });
  });
});
