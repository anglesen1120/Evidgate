// `evidgate runs exec`: child exit code passthrough, refusals before the child starts, the
// cancel poll and the time limit, and the stopped-by marker that `runs finalize` reads.
import { mkdtemp, readFile, readdir, rm, stat, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { main } from '../main.js';
import { FakeSchedule, processAlive } from '../run/guard.testing.js';

import { devExchangeAnswer, devToken, mintedToken } from './devExchange.testing.js';
import { jsonResponse, stubFetch, type Captured } from './cliSpec.testing.js';
import { member, page, useBuildSpec } from './manifestsBuild.testing.js';
import { producerId, runId, shard, manifestHash } from './runsFinalize.testing.js';

const project = 'proj-1';

function capture(): Captured {
  const stdout: string[] = [];
  const stderr: string[] = [];
  return {
    io: { stdout: (text) => stdout.push(text), stderr: (text) => stderr.push(text) },
    stdout,
    stderr,
  };
}

describe('runs exec', () => {
  const build = useBuildSpec('evidgate-exec-');
  const dirs: string[] = [];

  afterEach(async () => {
    await Promise.all(dirs.splice(0).map((dir) => rm(dir, { recursive: true, force: true })));
  });

  async function root(): Promise<string> {
    const dir = await mkdtemp(join(tmpdir(), 'evidgate-exec-'));
    dirs.push(dir);
    return dir;
  }

  async function manifestWithLimit(): Promise<string> {
    const fixture = await build.setup();
    const plan = stubFetch(() => jsonResponse(200, page([member(1)]))).fetchImpl;
    const outcome = await build.run(fixture, plan, [...fixture.args, '--shard-max-duration', '60']);
    expect(outcome.code).toBe(0);
    return fixture.out;
  }

  function env(rootDir: string, spoolDir: string): Record<string, string> {
    return {
      EVIDGATE_API_URL: 'http://127.0.0.1:8080',
      EVIDGATE_PROJECT: project,
      EVIDGATE_ENV: 'dev',
      EVIDGATE_DEV_TOKEN: devToken,
      EVIDGATE_CACHE_DIR: join(rootDir, 'cache'),
      EVIDGATE_SPOOL_DIR: spoolDir,
    };
  }

  function decisionFetch(runState: () => string) {
    return stubFetch((call) => {
      const exchange = devExchangeAnswer(call.request, {
        projectId: '5a0b1c2d-3e4f-4a5b-8c6d-7e8f9a0b1c2d',
        expiresAt: new Date(Date.now() + 30 * 60_000).toISOString(),
      });
      if (exchange !== undefined) return exchange;
      if (call.url.endsWith('/decision')) {
        return jsonResponse(200, { run_state: runState() });
      }
      return new Response(null, { status: 202 });
    });
  }

  it('RunsExec_PassesChildExitCodeThrough_WithoutLeakingTokenOrCommand', async () => {
    const dir = await root();
    const stub = decisionFetch(() => 'pending');
    const out = capture();
    const secret = 'exec-only-env-sentinel-value';
    const code = await main(
      [
        'runs',
        'exec',
        '--run',
        runId,
        '--shard',
        '1',
        '--',
        process.execPath,
        '-e',
        'process.exit(7)',
      ],
      { ...env(dir, join(dir, 'spool')), EVIDGATE_EXEC_SPEC_SECRET: secret },
      out.io,
      { fetch: stub.fetchImpl, pollIntervalMs: 10_000, random: () => 0.5 },
    );

    expect(code).toBe(7);
    expect(out.stderr).toEqual([
      'evidgate: no time limit applies to this shard (cancel poll only)\n',
    ]);
    const all = `${out.stdout.join('')}${out.stderr.join('')}`;
    expect(all).not.toContain(devToken);
    expect(all).not.toContain(mintedToken);
    expect(all).not.toContain(secret);
    expect(all).not.toContain(process.execPath);
  });

  it('RunsExec_RefusesBeforeSpawn_ForMissingSeparatorBadManifestAndMissingShard', async () => {
    const dir = await root();
    const side = join(dir, 'spawned');
    const command = [
      process.execPath,
      '-e',
      "require('node:fs').writeFileSync(process.argv[1], 'ran')",
      side,
    ];
    const bad = join(dir, 'bad.json');
    await writeFile(bad, '{not json');
    const stub = decisionFetch(() => 'pending');
    const deps = { fetch: stub.fetchImpl, pollIntervalMs: 10_000, random: () => 0.5 };
    const spool = join(dir, 'spool');

    const noSeparator = capture();
    expect(
      await main(
        ['runs', 'exec', '--run', runId, '--shard', '1', 'true'],
        env(dir, spool),
        noSeparator.io,
        deps,
      ),
    ).toBe(3);
    expect(noSeparator.stderr.join('')).toContain('runs exec requires --');

    const badManifest = capture();
    expect(
      await main(
        ['runs', 'exec', '--run', runId, '--shard', '1', '--manifest', bad, '--', ...command],
        env(dir, spool),
        badManifest.io,
        deps,
      ),
    ).toBe(3);
    expect(badManifest.stderr.join('')).toContain('evidgate: error manifest_invalid:');

    const manifest = await manifestWithLimit();
    const before = stub.calls.length;
    const missingShard = capture();
    expect(
      await main(
        ['runs', 'exec', '--run', runId, '--shard', '2', '--manifest', manifest, '--', ...command],
        env(dir, spool),
        missingShard.io,
        deps,
      ),
    ).toBe(3);
    expect(missingShard.stderr.join('')).toContain('evidgate: error manifest_shard_missing:');
    expect(stub.calls).toHaveLength(before);
    await expect(stat(side)).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('RunsExec_LimitWithoutSpoolDir_RefusesBeforeSpawn', async () => {
    const dir = await root();
    const side = join(dir, 'spawned');
    const manifest = await manifestWithLimit();
    const stub = decisionFetch(() => 'pending');
    const out = capture();
    const noSpool = env(dir, join(dir, 'spool'));
    delete (noSpool as Partial<Record<string, string>>)['EVIDGATE_SPOOL_DIR'];

    const code = await main(
      [
        'runs',
        'exec',
        '--run',
        runId,
        '--shard',
        '1',
        '--manifest',
        manifest,
        '--',
        process.execPath,
        '-e',
        "require('node:fs').writeFileSync(process.argv[1], 'ran')",
        side,
      ],
      noSpool,
      out.io,
      { fetch: stub.fetchImpl, pollIntervalMs: 10_000, random: () => 0.5 },
    );

    expect(code).toBe(3);
    expect(out.stderr.join('')).toContain('evidgate: error missing_config:');
    expect(out.stderr.join('')).toContain('EVIDGATE_SPOOL_DIR');
    expect(stub.calls).toHaveLength(0);
    await expect(stat(side)).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('RunsExec_TimeoutWritesMarkerAndFinalizeSendsStoppedBy', async () => {
    const dir = await root();
    const spool = join(dir, 'spool');
    const ready = join(dir, 'ready');
    const seen = join(dir, 'seen');
    const manifest = await manifestWithLimit();
    const schedule = new FakeSchedule();
    const stub = decisionFetch(() => 'pending');
    const out = capture();
    const marker = join(spool, runId, producerId, 'stopped-by');
    const child = [
      '-e',
      `const { existsSync, writeFileSync } = require('node:fs');
       process.on('SIGINT', () => {
         writeFileSync(${JSON.stringify(seen)}, existsSync(${JSON.stringify(marker)}) ? 'present' : 'missing');
         process.exit(0);
       });
       writeFileSync(${JSON.stringify(ready)}, 'up');
       setInterval(() => {}, 1000)`,
    ];

    const running = main(
      [
        'runs',
        'exec',
        '--run',
        runId,
        '--shard',
        '1',
        '--manifest',
        manifest,
        '--',
        process.execPath,
        ...child,
      ],
      env(dir, spool),
      out.io,
      {
        fetch: stub.fetchImpl,
        now: schedule.now,
        setTimer: schedule.setTimer,
        clearTimer: schedule.clearTimer,
        pollIntervalMs: 10_000,
        random: () => 0.5,
      },
    );
    await vi.waitFor(async () => {
      await expect(stat(ready)).resolves.toBeDefined();
    });
    await schedule.advance(60_000);
    const code = await running;

    expect(code).toBe(5);
    expect(out.stderr.join('')).toContain('the shard ran past its time limit');
    expect(await readFile(seen, 'utf8')).toBe('present');
    const markerDir = join(spool, runId, producerId);
    expect(await readFile(marker, 'utf8')).toBe('shard_timeout\n');
    if (process.platform !== 'win32') {
      expect((await stat(marker)).mode & 0o777).toBe(0o600);
    }

    const finalize = capture();
    expect(
      await main(
        [
          'runs',
          'finalize',
          '--run',
          runId,
          '--producer',
          producerId,
          '--shard',
          String(shard),
          '--manifest-hash',
          manifestHash,
        ],
        env(dir, spool),
        finalize.io,
        { fetch: stub.fetchImpl, sleep: () => Promise.resolve(), random: () => 0 },
      ),
    ).toBe(0);
    const post = stub.calls.find((call) => call.url.endsWith(`/v1/runs/${runId}/finalize`));
    expect(JSON.parse(post?.body.toString('utf8') ?? '{}')).toMatchObject({
      producer_id: producerId,
      stopped_by: 'shard_timeout',
    });
    await expect(stat(markerDir)).rejects.toMatchObject({ code: 'ENOENT' });
  });

  it('RunsExec_MarkerWriteFails_WarnsToFinalizeWithStoppedBy', async () => {
    const dir = await root();
    const spool = join(dir, 'spool');
    await writeFile(spool, 'not a directory');
    const ready = join(dir, 'ready');
    const manifest = await manifestWithLimit();
    const schedule = new FakeSchedule();
    const stub = decisionFetch(() => 'pending');
    const out = capture();
    const child = [
      '-e',
      `require('node:fs').writeFileSync(${JSON.stringify(ready)}, 'up'); setInterval(() => {}, 1000)`,
    ];

    const running = main(
      [
        'runs',
        'exec',
        '--run',
        runId,
        '--shard',
        '1',
        '--manifest',
        manifest,
        '--',
        process.execPath,
        ...child,
      ],
      env(dir, spool),
      out.io,
      {
        fetch: stub.fetchImpl,
        now: schedule.now,
        setTimer: schedule.setTimer,
        clearTimer: schedule.clearTimer,
        pollIntervalMs: 10_000,
        random: () => 0.5,
      },
    );
    await vi.waitFor(async () => {
      await expect(stat(ready)).resolves.toBeDefined();
    });
    await schedule.advance(60_000);
    const code = await running;

    expect(code).toBe(5);
    const stderr = out.stderr.join('');
    expect(stderr).toContain('its marker could not be written');
    expect(stderr).toContain("run 'runs finalize' with --stopped-by shard_timeout");
  });

  it('RunsExec_CanceledStopsChildAndGrandchild_AndWritesNoMarker', async () => {
    const dir = await root();
    const spool = join(dir, 'spool');
    const pidsFile = join(dir, 'pids');
    let canceled = false;
    const schedule = new FakeSchedule();
    const stub = decisionFetch(() => (canceled ? 'canceled' : 'pending'));
    const out = capture();
    const script = `
      const { writeFileSync } = require('node:fs');
      const { spawn } = require('node:child_process');
      const other = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], { stdio: 'ignore' });
      writeFileSync(${JSON.stringify(pidsFile)}, process.pid + ' ' + other.pid);
      setInterval(() => {}, 1000);
    `;
    const running = main(
      ['runs', 'exec', '--run', runId, '--shard', '1', '--', process.execPath, '-e', script],
      env(dir, spool),
      out.io,
      {
        fetch: stub.fetchImpl,
        now: schedule.now,
        setTimer: schedule.setTimer,
        clearTimer: schedule.clearTimer,
        pollIntervalMs: 10_000,
        random: () => 0.5,
      },
    );
    await vi.waitFor(async () => {
      expect((await readFile(pidsFile, 'utf8')).split(' ')).toHaveLength(2);
    });
    const pids = (await readFile(pidsFile, 'utf8')).split(' ').map(Number);
    canceled = true;
    await schedule.advance(10_000);
    const code = await running;

    expect(code).toBe(4);
    expect(out.stderr.join('')).toContain('the run was canceled; the shard was stopped');
    await vi.waitFor(() => expect(pids.filter(processAlive)).toEqual([]));
    const left = await readdir(spool, { recursive: true }).catch(() => []);
    expect(left.filter((path) => String(path).endsWith('stopped-by'))).toEqual([]);
  });
});
