// Proofs against real containers. Each prints what the runtime still lists for the job's agent
// afterwards, which must be nothing.
import { execFileSync, spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import {
  chmodSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { systemClock } from '../clock.js';
import { createLog } from '../log.js';

import { agentLabel, jobLabels } from './containerArgs.js';
import {
  createWorld,
  docker,
  job,
  labelled,
  options,
  spoolFiles,
  type PlanChanges,
  type ProofWorld,
} from './containerProof.testing.js';
import { createEngineRunner } from './engineRunner.js';
import { reporterMounts } from './reporterMounts.js';
import { commandLineRuntime } from './runtime.js';
import { preflightSandbox, startSandbox, type Sandbox } from './start.js';
import type { EngineResult } from './types.js';
import { openWorkspaces } from './workspace.js';

// Never skipped here: the `vitest-containers` stage of verify.sh decides whether this file runs,
// and a host without Linux, or without a recent Docker, fails it.
const slow = { timeout: 300_000 };

describe('sandbox in real containers', () => {
  let directory: string;
  let world: ProofWorld;
  let sandbox: Sandbox;
  // Only what setup got to create, so a failed setup leaves no helper container behind.
  const cleanups: (() => unknown)[] = [];

  beforeAll(async () => {
    // Before anything reaches Docker: on another system the helpers would still pull images.
    if (process.platform !== 'linux') throw new Error('the container proofs need a Linux host');
    directory = mkdtempSync(join(tmpdir(), 's806-proof-'));
    cleanups.push(() => {
      rmSync(directory, { recursive: true, force: true });
    });
    world = await createWorld(directory);
    cleanups.push(() => {
      world.close();
    });
    sandbox = await startSandbox(options(world));
    cleanups.push(() => sandbox.close());
  }, 900_000);

  afterAll(async () => {
    for (const cleanup of cleanups.reverse()) await cleanup();
  });

  /** Runs one job and checks that nothing of it remains. */
  async function run(changes: PlanChanges, signal?: AbortSignal) {
    const next = job(world, changes, signal);
    const result = await sandbox.run(next);
    expectNothingLeft(next.jobId);
    return { result, spool: next.spoolDirectory, jobId: next.jobId };
  }

  function expectNothingLeft(jobId: string): void {
    const left = labelled(`${agentLabel}=${world.agentId}`);
    const workspace = join(world.config.workspaceRoot, jobId);
    console.log(
      `job ${jobId}: docker ps -a / network ls / volume ls by label = ${JSON.stringify(left)}; ` +
        `workspace exists = ${String(existsSync(workspace))}`,
    );
    expect(left).toBe('');
    expect(existsSync(workspace)).toBe(false);
  }

  function expectNoSecretLogged(): void {
    const text = world.lines.join('');
    for (const secret of [world.token, world.jobToken, 'evidgate.test']) {
      expect(text).not.toContain(secret);
    }
  }

  it('run_PinnedProject_ChecksOutInstallsAndRunsBothTests', slow, async () => {
    const { result, spool } = await run({});

    expect(result).toEqual({ kind: 'finished', exitCode: 0 });
    const files = spoolFiles(spool);
    console.log(`spool: ${files.join(', ')}`);
    const finished = files
      .filter((file) => file.endsWith('.jsonl'))
      .flatMap((file) => readFileSync(join(spool, file), 'utf8').split('\n'))
      .filter((line) => line !== '')
      .map((line) => JSON.parse(line) as { readonly type: string })
      .filter((event) => event.type === 'test.finished');
    console.log(`test.finished events: ${String(finished.length)}`);
    expect(finished).toHaveLength(2);
  });

  it('run_HostileTest_ReachesNothingOutsideItsSandbox', slow, async () => {
    mkdirSync(join(world.config.workspaceRoot, world.otherJobId, 'checkout'), {
      recursive: true,
    });
    writeFileSync(
      join(world.config.workspaceRoot, world.otherJobId, 'checkout', 'package.json'),
      '{}',
    );

    const { result, spool } = await run({ spec: 'probe.spec.js' });

    expect(result).toEqual({ kind: 'finished', exitCode: 0 });
    const probe = JSON.parse(readFileSync(join(spool, 'probe.json'), 'utf8')) as Record<
      string,
      unknown
    >;
    console.log(JSON.stringify(probe, null, 2));
    for (const name of [
      'agent key',
      'agent key through init',
      'other workspace',
      'docker socket',
      'run docker socket',
      'podman socket',
    ]) {
      expect(probe[`read ${name}`], name).toMatch(/^refused/);
    }
    expect(probe['host process environment']).toBe(false);
    expect(probe['agent variable']).toBe(false);
    expect(probe['uid']).toBe(process.getuid?.());
    expect(probe['become root']).toMatch(/^refused/);
    expect(probe['write root file system']).toBe('refused: EROFS');
    expect(probe['process status']).toEqual([
      'CapEff:\t0000000000000000',
      'NoNewPrivs:\t1',
      'Seccomp:\t2',
    ]);
    expect(probe['allowed host']).toBe('reached: 200');
    expect(probe['listed address']).toBe('reached: 200');
    for (const name of ['other port', 'direct address', 'outside host', 'metadata proxy']) {
      expect(probe[name], name).toBe('reached: 403');
    }
    for (const name of ['other network proxy', 'private name', 'mixed name', 'proxy manager']) {
      expect(probe[name], name).toBe('reached: 403');
    }
    for (const name of [
      'outside name',
      'metadata direct',
      'host direct',
      'internet direct',
      'other network direct',
      'browser without proxy',
    ]) {
      expect(probe[name], name).toMatch(/^refused/);
    }
    expect(probe['variables']).not.toContain('EVIDGATE_PROOF_CANARY');
    rmSync(join(world.config.workspaceRoot, world.otherJobId), { recursive: true });
  });

  it.each<[string, PlanChanges, string[]]>([
    ['BusyLoop', { spec: 'busy.spec.js', cpuMs: 20_000 }, ['cpu_time']],
    [
      'BusyLoopPastExecutionTime',
      { spec: 'busy.spec.js', executionTimeoutS: 30 },
      ['execution_time'],
    ],
    ['MemoryHog', { spec: 'memory.spec.js', memoryMb: 1024 }, ['memory']],
    ['ForkBomb', { spec: 'forks.spec.js' }, ['processes']],
    // Playwright keeps a test's output in memory: whichever bound is reached first ends it.
    ['EndlessOutput', { spec: 'output.spec.js', wallClockS: 40 }, ['wall_clock', 'memory']],
    ['TermIgnored', { spec: 'term.spec.js', wallClockS: 40 }, ['wall_clock']],
  ])('run_%s_EndsInsideTheLimit', slow, async (name, changes, limits) => {
    const started = Date.now();

    const { result } = await run(changes);

    console.log(`${name}: ${JSON.stringify(result)} after ${String(Date.now() - started)} ms`);
    expect(result.kind).toBe('limit');
    expect(limits).toContain(result.kind === 'limit' && result.limit);
    expect(Date.now() - started).toBeLessThan(180_000);
  });

  it('run_AfterTheLimits_TheAgentStillRunsAJob', slow, async () => {
    expect((await run({})).result).toEqual({ kind: 'finished', exitCode: 0 });
  });

  async function expectAbortWithinGrace(
    target: Sandbox,
    changes: PlanChanges,
    reached: (spool: string) => boolean,
  ): Promise<void> {
    const abort = new AbortController();
    const next = job(world, changes, abort.signal);
    const running = target.run(next);
    await expect
      .poll(() => reached(next.spoolDirectory), { timeout: 120_000, interval: 100 })
      .toBe(true);
    const aborted = Date.now();
    abort.abort();

    const result: EngineResult = await running;

    console.log(`aborted: ${JSON.stringify(result)} gone after ${String(Date.now() - aborted)} ms`);
    expect(result).toEqual({ kind: 'aborted' });
    expect(Date.now() - aborted).toBeLessThan(10_000);
    expectNothingLeft(next.jobId);
  }

  const requested = (path: string) => (): boolean => {
    const log = join(directory, 'markers', 'requests');
    return existsSync(log) && readFileSync(log, 'utf8').includes(path);
  };

  it('abort_DuringCheckout_LeavesNothing', slow, async () => {
    const repo = world.repositoryUrl.replace('project.git', 'slow.git');

    await expectAbortWithinGrace(sandbox, { repo }, requested('/slow.git'));
  });

  it('abort_DuringTest_LeavesNothing', slow, async () => {
    await expectAbortWithinGrace(sandbox, { spec: 'term.spec.js' }, (spool) =>
      existsSync(join(spool, 'started')),
    );
  });

  it('abort_DuringInstall_LeavesNothing', slow, async () => {
    await sandbox.close();
    const url = `${new URL(world.repositoryUrl).origin}/hang/`;
    const registry = {
      url,
      host: 'git.evidgate.test',
      port: Number(new URL(url).port),
      private: true,
      caFile: join(directory, 'server', 'cert.pem'),
    };
    const hanging = await startSandbox(options(world, { ...world.config, registry }));
    try {
      await expectAbortWithinGrace(hanging, {}, requested('/hang/'));
    } finally {
      await hanging.close();
      sandbox = await startSandbox(options(world));
    }
  });

  it('abort_DuringImagePull_LeavesNothing', slow, async () => {
    await sandbox.close();
    const engines = new Map([['playwright', `localhost:${String(world.hangPort)}/evidgate/hang`]]);
    const hanging = await startSandbox(options(world, { ...world.config, engines }));
    let connected = false;
    world.hang.once('connection', () => {
      connected = true;
    });
    try {
      await expectAbortWithinGrace(hanging, {}, () => connected);
    } finally {
      await hanging.close();
      sandbox = await startSandbox(options(world));
    }
  });

  it('start_AfterTheAgentWasKilled_RemovesExactlyItsLeftovers', slow, async () => {
    await sandbox.close();
    const next = job(world, { spec: 'term.spec.js' });
    const child = spawn(
      process.execPath,
      [join(import.meta.dirname, 'containerProofAgent.testing.mjs')],
      { stdio: ['pipe', 'inherit', 'inherit'] },
    );
    child.stdin.end(
      JSON.stringify({
        config: world.config,
        engines: [...world.config.engines],
        repositories: [...world.config.repositories],
        agentId: world.agentId,
        jobId: next.jobId,
        plan: next.plan,
        jobToken: world.jobToken,
        spoolDirectory: next.spoolDirectory,
        token: world.token,
        serverAddress: await world.lookup('git.evidgate.test'),
      }),
    );
    await expect
      .poll(() => existsSync(join(next.spoolDirectory, 'started')), { timeout: 120_000 })
      .toBe(true);
    child.kill('SIGKILL');
    // Its own name, another agent's label.
    const foreign = `evidgate-${next.jobId}-test-foreign`;
    const otherLabels = jobLabels(randomUUID(), next.jobId).flatMap((label) => ['--label', label]);
    docker('create', '--name', foreign, ...otherLabels, world.config.proxyImage);
    const before = labelled(`${agentLabel}=${world.agentId}`);
    console.log(`after SIGKILL: ${before}`);
    expect(before).not.toBe('');

    sandbox = await startSandbox(options(world));

    expectNothingLeft(next.jobId);
    expect(docker('inspect', '--format', '{{.Name}}', foreign)).toContain(foreign);
    docker('rm', '-f', '-v', foreign);
  });

  it('preflight_UnfitHostOrConfiguration_IsRefusedBeforeAnyContainer', slow, async () => {
    const facts = options(world).facts;
    const open = join(directory, 'open-root');
    mkdirSync(open, { mode: 0o755 });
    // The umask of the machine must not decide what this proves.
    chmodSync(open, 0o755);
    const before = docker('ps', '-a', '-q', '--filter', `label=${agentLabel}`);

    await expect(preflightSandbox(world.config, { ...facts, uid: 0 })).rejects.toMatchObject({
      code: 'sandbox_root_user',
    });
    await expect(
      preflightSandbox(world.config, facts, commandLineRuntime('docker', {}, '/nonexistent')),
    ).rejects.toMatchObject({ code: 'sandbox_runtime_unavailable' });
    await expect(
      preflightSandbox({ ...world.config, workspaceRoot: open }, facts),
    ).rejects.toMatchObject({ code: 'workspace_root_refused' });

    const unlisted = await run({ repo: 'https://elsewhere.example/repo.git' });
    expect(unlisted.result).toMatchObject({ code: 'repository_not_listed' });
    const unconfigured = job(world);
    await sandbox.close();
    const bare = await startSandbox(options(world, { ...world.config, engines: new Map() }));
    expect(await bare.run(unconfigured)).toMatchObject({ code: 'engine_not_configured' });
    await bare.close();
    sandbox = await startSandbox(options(world));
    expect(docker('ps', '-a', '-q', '--filter', `label=${agentLabel}`)).toBe(before);
  });

  it.each<[string, () => PlanChanges, string, string]>([
    ['UnknownCommit', () => ({ commit: '0'.repeat(40) }), 'checkout', 'fetch_failed'],
    ['MissingLockFile', () => ({ commit: world.commits.noLock }), 'install', 'lock_file_missing'],
    ['InstallError', () => ({ commit: world.commits.badIntegrity }), 'install', 'install_failed'],
    [
      'MissingDigest',
      () => ({ imageDigest: `sha256:${'0'.repeat(64)}` }),
      'image',
      'image_unavailable',
    ],
    ['WrongEngineVersion', () => ({ version: '1.0.0' }), 'engine', 'engine_version_mismatch'],
  ])('run_%s_FailsSetupBeforeAnyTest', slow, async (_name, changes, phase, code) => {
    const { result, spool } = await run(changes());

    console.log(JSON.stringify(result));
    expect(result).toMatchObject({ kind: 'setup_failed', phase, code });
    if (code === 'engine_version_mismatch') {
      expect(result).toMatchObject({ versions: { expected: '1.0.0', found: '1.66.1' } });
    }
    expect(spoolFiles(spool)).toEqual([]);
    expectNoSecretLogged();
  });

  it('run_WrongCredential_FailsCheckoutWithoutNamingIt', slow, async () => {
    await sandbox.close();
    const secrets = { ...options(world).secrets, env: { PROOF_REPO_TOKEN: 'not-the-token' } };
    const other = await startSandbox({ ...options(world), secrets });
    try {
      const next = job(world);
      const result = await other.run(next);
      expect(result).toMatchObject({
        kind: 'setup_failed',
        phase: 'checkout',
        code: 'fetch_failed',
      });
      expectNothingLeft(next.jobId);
      expect(spoolFiles(next.spoolDirectory)).toEqual([]);
      expectNoSecretLogged();
      expect(world.lines.join('')).not.toContain('not-the-token');
    } finally {
      await other.close();
      sandbox = await startSandbox(options(world));
    }
  });

  it('run_RepositoryWithLinksHooksAndScripts_ChangesNothingOutside', slow, async () => {
    await sandbox.close();
    const base = options(world);
    const workspaces = await openWorkspaces({
      root: world.config.workspaceRoot,
      uid: process.getuid?.() ?? -1,
      log: createLog(() => undefined),
    });
    const next = job(world);
    const workspace = await workspaces.create(next.jobId);
    const engine = createEngineRunner({
      config: world.config,
      agentId: world.agentId,
      secrets: base.secrets,
      runtime: commandLineRuntime('docker', process.env),
      clock: systemClock(),
      log: base.log,
      uid: process.getuid?.() ?? -1,
      gid: process.getgid?.() ?? -1,
      reporter: await reporterMounts(),
      graceMs: 3000,
      lookup: world.lookup,
    });
    try {
      const result = await engine.run({ ...next, workspace });

      expect(result).toEqual({ kind: 'finished', exitCode: 0 });
      for (const marker of ['lifecycle-ran', 'hook-ran', 'checkout/ran-lifecycle']) {
        expect(existsSync(join(workspace.directory, marker)), marker).toBe(false);
      }
      const checkout = join(workspace.directory, 'checkout');
      expect(readFileSync(join(checkout, 'filtered.txt'), 'utf8')).toBe('plain\n');
      const config = execFileSync('cat', [join(checkout, '.git', 'config')], { encoding: 'utf8' });
      expect(config).not.toContain('Authorization');
      expect(config).not.toContain(world.token);
    } finally {
      await workspace.dispose();
      await workspaces.close();
      sandbox = await startSandbox(options(world));
    }
    expect(readFileSync(world.outside, 'utf8')).toBe('untouched');
    expectNothingLeft(next.jobId);
  });
});
