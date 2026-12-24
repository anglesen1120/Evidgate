// `evidgate run` stopped by the cancel poll (exit 4, nothing sent) and by the shard time
// limit (exit 5, marker written, delivery finalized with `stopped_by`).
import { readFile, readdir, stat } from 'node:fs/promises';
import { join } from 'node:path';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { main } from '../main.js';

import { startFakeServer, type FakeServer } from './fakeServer.testing.js';
import { FakeSchedule, processAlive } from './guard.testing.js';
import {
  cliEnv,
  createProject,
  removeProject,
  runFlags,
  spec,
  testBlock,
  type Project,
} from './project.testing.js';

async function hangingProject(): Promise<Project> {
  return createProject({
    'playwright.config.mjs': `export default { testDir: './e2e', workers: 1, reporter: 'line' };`,
    'e2e/a.spec.mjs': spec(
      testBlock(
        1,
        'hangs',
        `const { writeFileSync } = await import('node:fs');
         const { spawn } = await import('node:child_process');
         const other = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], { stdio: 'ignore' });
         writeFileSync('pids', process.pid + ' ' + other.pid);
         await new Promise(() => {});`,
      ),
    ),
  });
}

interface Capture {
  readonly io: { stdout: (text: string) => void; stderr: (text: string) => void };
  readonly stdout: string[];
  readonly stderr: string[];
}

function capture(): Capture {
  const stdout: string[] = [];
  const stderr: string[] = [];
  return {
    io: { stdout: (text) => stdout.push(text), stderr: (text) => stderr.push(text) },
    stdout,
    stderr,
  };
}

describe('run stop reasons', { timeout: 60_000 }, () => {
  let server: FakeServer;
  let project: Project;

  afterEach(async () => {
    await server.close();
    await removeProject(project);
  });

  async function startRun(
    extraFlags: readonly string[],
    schedule: FakeSchedule,
    out: Capture,
  ): Promise<number> {
    const previous = process.cwd();
    process.chdir(project.root);
    try {
      return await main([...runFlags, ...extraFlags], cliEnv(project, server.url), out.io, {
        now: schedule.now,
        setTimer: schedule.setTimer,
        clearTimer: schedule.clearTimer,
        pollIntervalMs: 10_000,
        random: () => 0.5,
      });
    } finally {
      process.chdir(previous);
    }
  }

  async function spoolBytes(): Promise<number> {
    const entries = await readdir(project.spoolDir, { recursive: true, withFileTypes: true }).catch(
      () => [],
    );
    let total = 0;
    for (const entry of entries) {
      if (entry.isFile() && entry.name.endsWith('.jsonl')) {
        total += (await stat(join(entry.parentPath, entry.name))).size;
      }
    }
    return total;
  }

  async function waitPids(): Promise<number[]> {
    let pids: number[] = [];
    await vi.waitFor(
      async () => {
        const text = await readFile(join(project.root, 'pids'), 'utf8').catch(() => '');
        pids = text === '' ? [] : text.split(' ').map(Number);
        expect(pids).toHaveLength(2);
      },
      { timeout: 30_000 },
    );
    return pids;
  }

  it('Run_Canceled_StopsTheChildrenSendsNothingAndExitsFour', async () => {
    server = await startFakeServer(1);
    project = await hangingProject();
    const schedule = new FakeSchedule();
    const out = capture();

    const running = startRun([], schedule, out);
    const pids = await waitPids();
    await vi.waitFor(() => expect(schedule.pending()).toBeGreaterThan(0), { timeout: 10_000 });
    server.decision.runState = 'canceled';
    await schedule.advance(10_000);
    const code = await running;

    expect(code).toBe(4);
    expect(out.stderr.join('')).toContain(
      'the run was canceled; the tests were stopped and nothing was sent',
    );
    await vi.waitFor(() => expect(pids.filter(processAlive)).toEqual([]));
    expect(server.requests.filter((request) => request.path.endsWith('/events'))).toEqual([]);
    expect(server.runs.every((run) => run.finalizeBodies.length === 0)).toBe(true);
    const left = await readdir(project.spoolDir, { recursive: true }).catch(() => []);
    expect(left.filter((path) => String(path).endsWith('pointer.json'))).toEqual([]);
  });

  it('Run_ShardTimeout_WritesMarkerDeliversStoppedByAndExitsFive', async () => {
    server = await startFakeServer(1);
    project = await hangingProject();
    const schedule = new FakeSchedule();
    const out = capture();

    const running = startRun(['--shard-max-duration', '60'], schedule, out);
    const pids = await waitPids();
    // The reporter's run notes are already spooled; the timeout must purge them.
    expect(await spoolBytes()).toBeGreaterThan(0);
    await schedule.advance(60_000);
    const code = await running;

    expect(code).toBe(5);
    expect(out.stderr.join('')).toContain(
      'the shard ran past its time limit; recorded results were sent',
    );
    await vi.waitFor(() => expect(pids.filter(processAlive)).toEqual([]));
    expect(server.runs).toHaveLength(1);
    expect(server.runs[0]?.finalizeBodies).toEqual([
      expect.objectContaining({ stopped_by: 'shard_timeout', count: 0, last_sequence: 0 }),
    ]);
    expect(server.requests.filter((request) => request.path.endsWith('/events'))).toEqual([]);
    const left = await readdir(project.spoolDir, { recursive: true }).catch(() => []);
    expect(left.filter((path) => String(path).endsWith('stopped-by'))).toEqual([]);
  });
});
