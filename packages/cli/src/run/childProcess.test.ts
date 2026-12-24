import { spawnSync } from 'node:child_process';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { runChild } from './childProcess.js';
import { FakeSchedule, flushTurn, processAlive } from './guard.testing.js';
import { startGuard, type GuardStopReason } from './guard.js';

import type { ChildRunOptions } from './childProcess.js';

function options(script: string, output: string[] = []): ChildRunOptions {
  return {
    args: ['-e', script],
    cwd: process.cwd(),
    env: {},
    output: (text) => void output.push(text),
    errorOutput: () => undefined,
  };
}

describe('runChild', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('RunChild_GroupKillAnswersEperm_ReturnsTheExitCode', async () => {
    const kill = process.kill.bind(process);
    const spy = vi.spyOn(process, 'kill').mockImplementation((pid, signal) => {
      if (pid < 0) throw Object.assign(new Error('not permitted'), { code: 'EPERM' });
      return kill(pid, signal);
    });

    const result = await runChild(options('process.exit(7)'));

    expect(result.code).toBe(7);
    expect(spy).toHaveBeenCalled();
  });

  it('RunChild_GuardStop_KillsTheChildAndItsGrandchild', async () => {
    const output: string[] = [];
    const script = `
      const { spawn } = require('node:child_process');
      const other = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], { stdio: 'ignore' });
      process.stdout.write('PIDS ' + process.pid + ' ' + other.pid + '\\n');
      setInterval(() => {}, 1000);
    `;
    let stop: ((reason: GuardStopReason) => void) | undefined;
    const running = runChild({
      ...options(script, output),
      env: { ...process.env },
      graceMs: 500,
      guard: (stopGuard) => {
        stop = stopGuard;
        return () => undefined;
      },
    });
    await vi.waitFor(() => expect(/PIDS \d+ \d+/.test(output.join(''))).toBe(true));
    const pids = /PIDS (\d+) (\d+)/.exec(output.join(''))?.slice(1).map(Number) ?? [];
    expect(pids).toHaveLength(2);

    stop?.('canceled');
    const result = await running;

    expect(result.stoppedBy).toBe('canceled');
    await vi.waitFor(() => expect(pids.filter(processAlive)).toEqual([]));
  });

  it('RunChild_GuardStop_SendsSigintSoTheChildCleansUp', async () => {
    const root = await mkdtemp(join(tmpdir(), 'evidgate-child-'));
    const cleanup = join(root, 'cleanup');
    try {
      const output: string[] = [];
      const script = `
        const { writeFileSync } = require('node:fs');
        process.on('SIGTERM', () => {});
        process.on('SIGINT', () => {
          writeFileSync(${JSON.stringify(cleanup)}, 'clean');
          process.exit(0);
        });
        process.stdout.write('ready\\n');
        setInterval(() => {}, 1000);
      `;
      let stop: ((reason: GuardStopReason) => void) | undefined;
      const running = runChild({
        ...options(script, output),
        env: { ...process.env },
        graceMs: 250,
        guard: (stopGuard) => {
          stop = stopGuard;
          return () => undefined;
        },
      });
      await vi.waitFor(() => expect(output.join('')).toContain('ready'));

      stop?.('canceled');
      const result = await running;

      expect(result.stoppedBy).toBe('canceled');
      expect(result.code).toBe(0);
      expect(await readFile(cleanup, 'utf8')).toBe('clean');
    } finally {
      await rm(root, { recursive: true, force: true });
    }
  });

  it('RunChild_SigintIgnored_IsSigkilledAfterGraceWithItsGrandchild', async () => {
    const root = await mkdtemp(join(tmpdir(), 'evidgate-child-'));
    const mark = join(root, 'int-received');
    try {
      const output: string[] = [];
      const script = `
        const { writeFileSync } = require('node:fs');
        const { spawn } = require('node:child_process');
        const other = spawn(process.execPath, [
          '-e',
          "process.on('SIGINT', () => {}); setInterval(() => {}, 1000)",
        ], { stdio: 'ignore' });
        process.on('SIGINT', () => {
          writeFileSync(${JSON.stringify(mark)}, 'int');
        });
        process.stdout.write('PIDS ' + process.pid + ' ' + other.pid + '\\n');
        setInterval(() => {}, 1000);
      `;
      let stop: ((reason: GuardStopReason) => void) | undefined;
      const running = runChild({
        ...options(script, output),
        env: { ...process.env },
        graceMs: 250,
        guard: (stopGuard) => {
          stop = stopGuard;
          return () => undefined;
        },
      });
      await vi.waitFor(() => expect(/PIDS \d+ \d+/.test(output.join(''))).toBe(true));
      const pids = /PIDS (\d+) (\d+)/.exec(output.join(''))?.slice(1).map(Number) ?? [];
      expect(pids).toHaveLength(2);

      stop?.('shard_timeout');
      const result = await running;

      expect(result.stoppedBy).toBe('shard_timeout');
      expect(await readFile(mark, 'utf8')).toBe('int');
      await vi.waitFor(() => expect(pids.filter(processAlive)).toEqual([]));
    } finally {
      await rm(root, { recursive: true, force: true });
    }
  });

  it('RunChild_WrapperExitsFirst_GrandchildKeepsGraceAndCleansUp', async () => {
    const root = await mkdtemp(join(tmpdir(), 'evidgate-child-'));
    const ready = join(root, 'ready');
    const cleanup = join(root, 'cleanup');
    try {
      const output: string[] = [];
      const grandchild = `
        const { writeFileSync } = require('node:fs');
        process.on('SIGINT', () => {});
        writeFileSync(${JSON.stringify(ready)}, 'ready');
        setTimeout(() => {
          writeFileSync(${JSON.stringify(cleanup)}, 'cleaned');
          process.exit(0);
        }, 1000);
        setInterval(() => {}, 1000);
      `;
      const script = `
        const { spawn } = require('node:child_process');
        spawn(process.execPath, ['-e', ${JSON.stringify(grandchild)}], { stdio: 'ignore' });
        process.on('SIGINT', () => process.exit(0));
        process.stdout.write('wrapper\\n');
        setInterval(() => {}, 1000);
      `;
      let stop: ((reason: GuardStopReason) => void) | undefined;
      const running = runChild({
        ...options(script, output),
        env: { ...process.env },
        graceMs: 3000,
        guard: (stopGuard) => {
          stop = stopGuard;
          return () => undefined;
        },
      });
      await vi.waitFor(async () => expect(await readFile(ready, 'utf8')).toBe('ready'));
      stop?.('shard_timeout');

      const result = await running;

      expect(result.stoppedBy).toBe('shard_timeout');
      expect(await readFile(cleanup, 'utf8')).toBe('cleaned');
    } finally {
      await rm(root, { recursive: true, force: true });
    }
  });

  it('RunChild_TimeoutStop_WaitsForMarkerBeforeSigintAndArmsGraceAfter', async () => {
    const root = await mkdtemp(join(tmpdir(), 'evidgate-child-'));
    const marker = join(root, 'stopped-by');
    const seen = join(root, 'seen');
    try {
      const output: string[] = [];
      const script = `
        const { existsSync, writeFileSync } = require('node:fs');
        process.on('SIGINT', () => {
          writeFileSync(${JSON.stringify(seen)}, existsSync(${JSON.stringify(marker)}) ? 'present' : 'missing');
          process.exit(0);
        });
        process.stdout.write('ready\\n');
        setInterval(() => {}, 1000);
      `;
      let stop: ((reason: GuardStopReason) => void) | undefined;
      const running = runChild({
        ...options(script, output),
        env: { ...process.env },
        graceMs: 200,
        beforeTimeoutStop: async () => {
          await new Promise<void>((resolve) => setTimeout(resolve, 300));
          await writeFile(marker, 'shard_timeout\n');
        },
        guard: (stopGuard) => {
          stop = stopGuard;
          return () => undefined;
        },
      });
      await vi.waitFor(() => expect(output.join('')).toContain('ready'));

      stop?.('shard_timeout');
      const result = await running;

      expect(result.stoppedBy).toBe('shard_timeout');
      expect(result.code).toBe(0);
      expect(await readFile(seen, 'utf8')).toBe('present');
    } finally {
      await rm(root, { recursive: true, force: true });
    }
  });

  it('RunChild_TimeoutStop_RejectingHookStillStopsTheChild', async () => {
    const root = await mkdtemp(join(tmpdir(), 'evidgate-child-'));
    const seen = join(root, 'seen');
    try {
      const output: string[] = [];
      const script = `
        const { writeFileSync } = require('node:fs');
        process.on('SIGINT', () => {
          writeFileSync(${JSON.stringify(seen)}, 'int');
          process.exit(0);
        });
        process.stdout.write('ready\\n');
        setInterval(() => {}, 1000);
      `;
      let stop: ((reason: GuardStopReason) => void) | undefined;
      const running = runChild({
        ...options(script, output),
        env: { ...process.env },
        graceMs: 500,
        beforeTimeoutStop: () => Promise.reject(new Error('marker write failed')),
        guard: (stopGuard) => {
          stop = stopGuard;
          return () => undefined;
        },
      });
      await vi.waitFor(() => expect(output.join('')).toContain('ready'));

      stop?.('shard_timeout');
      const result = await running;

      expect(result.stoppedBy).toBe('shard_timeout');
      expect(result.code).toBe(0);
      expect(await readFile(seen, 'utf8')).toBe('int');
    } finally {
      await rm(root, { recursive: true, force: true });
    }
  });

  it('RunChild_UserSignalWhileReapingGrace_SigkillsTheGroupAtOnce', async () => {
    if (process.platform === 'win32') return;
    const root = await mkdtemp(join(tmpdir(), 'evidgate-child-'));
    const ready = join(root, 'ready');
    const pidsFile = join(root, 'pids');
    let pids: number[] = [];
    let running: ReturnType<typeof runChild> | undefined;
    const others = process.listeners('SIGINT');
    process.removeAllListeners('SIGINT');
    try {
      const output: string[] = [];
      const grandchild = `
        const { writeFileSync } = require('node:fs');
        process.on('SIGINT', () => {});
        writeFileSync(${JSON.stringify(ready)}, 'ready');
        setInterval(() => {}, 1000);
      `;
      const script = `
        const { writeFileSync } = require('node:fs');
        const { spawn } = require('node:child_process');
        const other = spawn(process.execPath, ['-e', ${JSON.stringify(grandchild)}], {
          stdio: 'ignore',
        });
        writeFileSync(${JSON.stringify(pidsFile)}, process.pid + ' ' + other.pid);
        process.on('SIGINT', () => process.exit(0));
        process.stdout.write('ready\\n');
        setInterval(() => {}, 1000);
      `;
      let stop: ((reason: GuardStopReason) => void) | undefined;
      running = runChild({
        ...options(script, output),
        env: { ...process.env },
        graceMs: 3000,
        guard: (stopGuard) => {
          stop = stopGuard;
          return () => undefined;
        },
      });
      await vi.waitFor(async () => {
        expect(output.join('')).toContain('ready');
        expect(await readFile(ready, 'utf8').catch(() => '')).toBe('ready');
        expect((await readFile(pidsFile, 'utf8').catch(() => '')).split(' ')).toHaveLength(2);
      });
      pids = (await readFile(pidsFile, 'utf8')).split(' ').map(Number);
      const [wrapperPid, grandchildPid] = pids as [number, number];

      stop?.('shard_timeout');
      await vi.waitFor(() => expect(processAlive(wrapperPid)).toBe(false), { timeout: 2000 });
      // Let the direct child's exit event reach runChild; the grandchild is still reaping.
      await new Promise<void>((resolve) => setTimeout(resolve, 100));
      expect(processAlive(grandchildPid)).toBe(true);

      const at = Date.now();
      process.emit('SIGINT', 'SIGINT');
      const result = await running;
      const elapsed = Date.now() - at;

      expect(result.stoppedBy).toBe('shard_timeout');
      expect(result.interrupted).toBe(true);
      expect(elapsed).toBeLessThan(1000);
      await vi.waitFor(() => expect(processAlive(grandchildPid)).toBe(false), { timeout: 1000 });
    } finally {
      if (pids[0] !== undefined) {
        try {
          process.kill(-pids[0], 'SIGKILL');
        } catch {
          // The group is already gone.
        }
      }
      await running?.catch(() => undefined);
      process.removeAllListeners('SIGINT');
      for (const listener of others) process.on('SIGINT', listener);
      await rm(root, { recursive: true, force: true });
    }
  });

  it('RunChild_ChildExitsBeforeTheWatchdog_NeverTimesOut', async () => {
    const schedule = new FakeSchedule();
    const stops: GuardStopReason[] = [];
    const fetchPending: typeof fetch = (_input, init) =>
      new Promise((_, reject) => {
        init?.signal?.addEventListener('abort', () => {
          reject(new DOMException('aborted', 'AbortError'));
        });
      });
    let stop: ((reason: GuardStopReason) => void) | undefined;
    const result = await runChild({
      ...options('process.exit(0)'),
      guard: (stopGuard) => {
        stop = stopGuard;
        const guard = startGuard({
          runId: '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8',
          apiUrl: 'http://127.0.0.1:8080',
          token: () => Promise.resolve('egt_guard_spec_token'),
          limitSeconds: 1,
          onStop: (reason) => {
            stops.push(reason);
            stopGuard(reason);
          },
          fetch: fetchPending,
          now: schedule.now,
          setTimer: schedule.setTimer,
          clearTimer: schedule.clearTimer,
          random: () => 0.5,
        });
        return () => guard.stop();
      },
    });
    await flushTurn();

    expect(result.code).toBe(0);
    expect(result.stoppedBy).toBeUndefined();
    // Even a stop attempt after the exit is ignored, and the watchdog cannot fire.
    stop?.('shard_timeout');
    await schedule.advance(10_000);
    expect(stops).toEqual([]);
    expect(schedule.pending()).toBe(0);
  });

  it('RunChild_WatchdogAtTheMomentTheChildExits_IsNotATimeout', async () => {
    const output: string[] = [];
    let stop: ((reason: GuardStopReason) => void) | undefined;
    let fired = false;
    // (the watchdog stop is armed from the output callback, see below)
    const result = await runChild({
      ...options(`process.stdout.write('PID ' + process.pid + '\\n'); process.exit(0);`, output),
      guard: (stopGuard) => {
        stop = stopGuard;
        return () => undefined;
      },
      output: (text) => {
        output.push(text);
        const match = /PID (\d+)/.exec(text);
        if (match?.[1] === undefined || fired) return;
        fired = true;
        // Block this poll callback until the child has exited, so Node has not yet delivered
        // its exit event; the watchdog fires in the same moment.
        for (let i = 0; i < 500; i += 1) {
          const probe = spawnSync('ps', ['-o', 'stat=', '-p', match[1]], { encoding: 'utf8' });
          const stat = probe.stdout.trim();
          if (probe.status !== 0 || stat === '' || stat.startsWith('Z')) break;
        }
        // Fire from the next timers phase, as the watchdog does: the poll phase (where
        // Node handles SIGCHLD) runs between that timer and the setImmediate stop check.
        // Real time is required because this test is about the real event-loop phase order.
        setTimeout(() => stop?.('shard_timeout'), 0);
      },
    });

    expect(result.code).toBe(0);
    expect(result.stoppedBy).toBeUndefined();
  });

  it('RunChild_DetachedProcessHoldsThePipes_ReturnsAfterTheWait', async () => {
    const output: string[] = [];
    const script = `
      const { spawn } = require('node:child_process');
      const other = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], {
        detached: true,
        stdio: ['ignore', 'inherit', 'inherit'],
      });
      other.unref();
      process.stdout.write(String(other.pid));
    `;

    const result = await runChild({ ...options(script, output), pipeWaitMs: 200 });
    // Still alive: nothing but the wait ended the run. Killing it is the positive control.
    const alive = process.kill(Number(output.join('')), 'SIGKILL');

    expect(result.code).toBe(0);
    expect(alive).toBe(true);
  });
});
