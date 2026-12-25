// What the engine runner answers when a command of the runtime fails, what it removes at the end, and
// what the config's own ceilings do to a job.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { eventually } from '../agentFixture.testing.js';
import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';
import { useScratchDirectory, type ScratchDirectory } from '../scratchDirectory.testing.js';

import { createEngineRunner } from './engineRunner.js';
import { runInWorkspace } from './start.js';
import {
  agentId,
  createdNames,
  engineFixture,
  flagValues,
  jobId,
  sandboxConfig,
  stepCreates,
  type EngineFixture,
} from './engineFixture.testing.js';
import type { SetupPhase } from './types.js';

function refusal(phase: SetupPhase, code: string) {
  return { kind: 'setup_failed', phase, code };
}

/** A listing that still names a container, as after a removal that did not happen. */
const stillListed = (args: readonly string[]) =>
  args[0] === 'ps' ? { code: 0, stdout: `${'a'.repeat(64)}\n` } : undefined;

describe('createEngineRunner', () => {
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

  async function withConfig(config: ReturnType<typeof sandboxConfig>): Promise<EngineFixture> {
    fixture = await engineFixture({ base: scratch.path(), clock, config });
    return fixture;
  }

  function failCreateOf(container: string): void {
    fixture.fake.intercept = (args) =>
      args[0] === 'create' && flagValues(args, '--name')[0] === `evidgate-${jobId}-${container}`
        ? { code: 1, stdout: '' }
        : undefined;
  }

  describe('engine command failures', () => {
    it('EngineRunner_ProxyNotCreated_RefusesWithProxyFailedAndStartsNoStep', async () => {
      failCreateOf('proxy-checkout');
      expect(await fixture.run()).toEqual(refusal('network', 'proxy_failed'));
      expect(createdNames(fixture.fake)).toEqual([`evidgate-${jobId}-proxy-checkout`]);
    });

    it('EngineRunner_StepContainerNotCreated_RefusesWithContainerFailed', async () => {
      failCreateOf('install');
      expect(await fixture.run()).toEqual(refusal('install', 'container_failed'));
      expect(createdNames(fixture.fake)).not.toContain(`evidgate-${jobId}-test`);
    });
  });

  describe('limits of the config', () => {
    it('EngineRunner_JobAsksForMoreMemory_GetsTheConfiguredCeiling', async () => {
      fixture = await withConfig(
        sandboxConfig({ limits: { pids: 512, workspaceMb: 2048, cpus: 2, memoryMb: 512 } }),
      );
      await fixture.run();
      for (const args of stepCreates(fixture.fake)) {
        expect(flagValues(args, '--memory')).toEqual(['512m']);
      }
      expect(stepCreates(fixture.fake)).toHaveLength(3);
    });
  });

  describe('cleanup', () => {
    it('EngineRunner_FinishedJob_RemovesEverythingByLabels', async () => {
      await fixture.run();
      const filters = [
        '--filter',
        `label=evidgate.agent=${agentId}`,
        '--filter',
        `label=evidgate.job=${jobId}`,
      ];
      expect(fixture.fake.calls.at(-5)).toEqual(['ps', '-a', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.calls.at(-4)).toEqual(['network', 'ls', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.calls.at(-3)?.slice(0, 2)).toEqual(['network', 'rm']);
      expect(fixture.fake.calls.at(-2)).toEqual(['ps', '-a', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.calls.at(-1)).toEqual(['network', 'ls', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.containers.size).toBe(0);
      expect(fixture.fake.networks.size).toBe(0);
      expect(fixture.logs.some((entry) => entry.event === 'sandbox_resources_left')).toBe(false);
    });

    it('EngineRunner_ProxyNotRemoved_StopsBeforeTheNextStep', async () => {
      fixture.fake.stuckRemoval = true;
      expect(await fixture.run()).toEqual(refusal('network', 'proxy_not_removed'));
      expect(createdNames(fixture.fake)).toEqual([
        `evidgate-${jobId}-proxy-checkout`,
        `evidgate-${jobId}-checkout`,
      ]);
    });

    it('EngineRunner_LastProxyNotRemoved_KeepsTheTestResult', async () => {
      fixture.fake.intercept = (args) =>
        args[0] === 'rm' && args.at(-1) === `evidgate-${jobId}-proxy-test`
          ? { code: 1, stdout: '' }
          : undefined;
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 0 });
    });

    it('EngineRunner_AbortedWhileAnEarlierJobIsRemoved_ReturnsAborted', async () => {
      const runner = createEngineRunner(fixture.host);
      fixture.fake.intercept = (args) =>
        args[0] === 'network' && args[1] === 'rm' ? { code: 1, stdout: '' } : undefined;
      await runner.run(fixture.input);
      const run = fixture.fake.run.bind(fixture.fake);
      let stuck = false;
      // The engine stops answering: the removal of the earlier job never ends.
      fixture.fake.run = (args, options) => {
        if (args[0] !== 'ps') {
          return run(args, options);
        }
        stuck = true;
        return new Promise(() => undefined);
      };
      const controller = new AbortController();
      const running = runner.run({ ...fixture.input, signal: controller.signal });
      await eventually(() => stuck, 'the removal of the earlier job');
      controller.abort();
      expect(await running).toEqual({ kind: 'aborted' });
    });

    it('runInWorkspace_RemovalFails_SaysContainersWereLeftBeforeAfterRun', async () => {
      const seen: string[] = [];
      fixture.fake.intercept = stillListed;
      const workspaces = {
        create: () => Promise.resolve(fixture.input.workspace),
        openJob: () => Promise.reject(new Error('not expected in this spec')),
        removeLeftovers: () => Promise.resolve(),
        close: () => Promise.resolve(),
      };
      await runInWorkspace(
        createEngineRunner(fixture.host),
        workspaces,
        { ...fixture.input, jobId, onContainersLeft: () => seen.push('left') },
        () => undefined,
        () => Promise.resolve(void seen.push('after')),
      );
      expect(seen).toEqual(['left', 'after']);
    });

    it.each([
      { left: 'container', intercept: stillListed, abandons: 1 },
      {
        left: 'network',
        intercept: (args: readonly string[]) =>
          args[0] === 'network' && args[1] === 'rm' ? { code: 1, stdout: '' } : undefined,
        abandons: 0,
      },
    ])(
      'EngineRunner_RemovalFails($left)_RunsNothingUntilItIsGone',
      async ({ intercept, abandons }) => {
        let abandoned = 0;
        const workspace = { ...fixture.input.workspace, abandon: () => (abandoned += 1) };
        const runner = createEngineRunner(fixture.host);
        const run = () => runner.run({ ...fixture.input, workspace });
        fixture.fake.intercept = intercept;

        expect(await run()).toEqual({ kind: 'finished', exitCode: 0 });
        expect(abandoned).toBe(abandons);
        expect(fixture.logs).toContainEqual({
          event: 'sandbox_resources_left',
          fields: { job_id: jobId },
        });
        const before = createdNames(fixture.fake).length;
        expect(await run()).toEqual(refusal('workspace', 'earlier_job_not_removed'));
        expect(createdNames(fixture.fake)).toHaveLength(before);

        fixture.fake.intercept = undefined;
        expect(await run()).toEqual({ kind: 'finished', exitCode: 0 });
      },
    );
  });
});
