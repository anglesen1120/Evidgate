// `evidgate run` when it is stopped, when its parts die, against the oldest supported
// Playwright and next to the same steps run one by one.
import { execFile } from 'node:child_process';
import { mkdtemp, readdir, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { promisify } from 'node:util';

import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';

import { revision, startFakeServer, type FakeRun, type FakeServer } from './fakeServer.testing.js';
import {
  cliEnv,
  createProject,
  environmentRevision,
  removeProject,
  runCli,
  runFlags,
  spec,
  startCli,
  testBlock,
  type Project,
} from './project.testing.js';

const run = promisify(execFile);

/**
 * A test that starts a process of its own, names both, and then does `after`. That process
 * only has to outlive the command, so that its absence proves the command killed it.
 */
function spawning(after: string): Record<string, string> {
  return {
    'playwright.config.mjs': `export default { testDir: './e2e', workers: 1, timeout: 60000 };`,
    'e2e/a.spec.mjs': spec(
      testBlock(1, 'quick'),
      testBlock(
        2,
        'spawns',
        `const { spawn } = await import('node:child_process');
         const other = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], { stdio: 'ignore' });
         const { writeFileSync } = await import('node:fs');
         writeFileSync('pids', process.pid + ' ' + other.pid);
         console.log('PIDS ' + process.pid + ' ' + other.pid);
         ${after}`,
      ),
    ),
  };
}

function alive(pid: number): boolean {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
}

/** Both processes the test named; a file, because a killed runner forwards no output. */
async function expectGone(project: Project): Promise<void> {
  const pids = (await readFile(join(project.root, 'pids'), 'utf8')).split(' ').map(Number);
  expect(pids).toHaveLength(2);
  await vi.waitFor(() => expect(pids.filter(alive)).toEqual([]));
}

async function left(project: Project): Promise<string[]> {
  return await readdir(project.spoolDir, { recursive: true });
}

let server: FakeServer;
let project: Project;

beforeEach(async () => {
  server = await startFakeServer(3);
});

afterEach(async () => {
  await server.close();
  await removeProject(project);
});

// Each case starts Playwright at least once.
describe('run stopped or broken', { timeout: 60_000 }, () => {
  it('Run_Interrupted_LeavesNoProcessAndTheSameCommandDeliversTheSpool', async () => {
    project = await createProject(spawning('await new Promise(() => {});'));
    const running = startCli(project, cliEnv(project, server.url), runFlags);
    running.child.stdout?.on('data', (text: string) => {
      if (text.includes('PIDS ')) running.child.kill('SIGINT');
    });

    const stopped = await running.done;
    const again = await runCli(project, server.url);

    expect(stopped.code).toBe(3);
    expect(stopped.stderr).toContain('evidgate: error interrupted:');
    expect(stopped.stderr).toContain('run the same command again');
    await expectGone(project);
    expect(again.code).toBe(0);
    expect(again.stdout).toContain('evidgate: resumed run ');
    expect(again.stdout).not.toContain('PIDS ');
    expect(server.runs).toHaveLength(1);
  });

  it('Run_PlaywrightKilled_LeavesNoProcessAndAResumableSpool', async () => {
    project = await createProject(
      spawning(`process.kill(process.ppid, 'SIGKILL'); await new Promise(() => {});`),
    );

    const crashed = await runCli(project, server.url);
    const kept = await left(project);
    const again = await runCli(project, server.url);

    expect(crashed.code).toBe(3);
    expect(crashed.stderr).toContain('evidgate: error interrupted:');
    await expectGone(project);
    expect(kept.some((path) => path.endsWith('.jsonl'))).toBe(true);
    expect(again.code).toBe(0);
    expect(server.runs).toHaveLength(1);
  });

  it('Run_KilledAfterTheCreate_ReachesTheSameRunAgain', async () => {
    project = await createProject(spawning(''));
    const running = startCli(project, cliEnv(project, server.url), runFlags);
    server.faults.onCreate = async () => {
      running.child.kill('SIGKILL');
      await running.done;
    };

    await running.done;
    server.faults.onCreate = undefined;
    const again = await runCli(project, server.url);

    expect(again.stderr).not.toContain('evidgate: error');
    expect(again.stdout).toContain(`evidgate: resumed run ${server.runs[0]?.id ?? ''} `);
    expect(server.runs).toHaveLength(1);
  });
});

/** `evidgate run` needs `--add-reporter`; this proves it on the floor of the range. */
describe('run on the lowest supported Playwright', { timeout: 60_000 }, () => {
  const lowest = '1.63.0';
  let installed = '';

  beforeAll(async () => {
    installed = await mkdtemp(join(tmpdir(), 'evidgate-playwright-lowest-'));
    // Pinned and integrity-checked by npm; a root alias would take over the `playwright` bin.
    await run(
      'npm',
      [
        'install',
        '--no-package-lock',
        '--ignore-scripts',
        '--no-audit',
        '--no-fund',
        '--prefer-offline',
        `@playwright/test@${lowest}`,
      ],
      { cwd: installed },
    );
  }, 180_000);

  afterAll(async () => {
    await rm(installed, { recursive: true, force: true });
  });

  it('Run_LowestSupportedPlaywright_KeepsTheirReportersAndRecords', async () => {
    project = await createProject(
      {
        'playwright.config.mjs': `export default { testDir: './e2e', reporter: [['json', { outputFile: 'own.json' }], ['line']] };`,
        'e2e/a.spec.mjs': spec(testBlock(1, 'one'), testBlock(2, 'two')),
      },
      { playwright: join(installed, 'node_modules/@playwright/test') },
    );

    const outcome = await runCli(project, server.url);

    expect(outcome.stderr).not.toContain('evidgate: error');
    expect(outcome.stdout).toContain('tests=2 passed=2 ');
    // Their reporter's own file names the runner that ran.
    const own = JSON.parse(await readFile(join(project.root, 'own.json'), 'utf8')) as {
      config: { version: string };
    };
    expect(own.config.version).toBe(lowest);
    expect(server.runs[0]?.events.filter((event) => event.type === 'test.finished')).toHaveLength(
      2,
    );
  });
});

/** How many events of each type every test produced. */
function shape(current: FakeRun | undefined): Record<string, number> {
  const counts: Record<string, number> = {};
  for (const event of current?.events ?? []) {
    const name = `${event.execution_key ?? ''} ${event.type} ${String(event.attempt_no)}`;
    counts[name] = (counts[name] ?? 0) + 1;
  }
  return counts;
}

describe('run next to the manual steps', { timeout: 60_000 }, () => {
  it('Run_SameTests_RecordsTheSameEventsAsTheStepsOneByOne', async () => {
    project = await createProject({
      'playwright.config.mjs': `export default { testDir: './e2e', retries: 1, workers: 1 };`,
      'e2e/a.spec.mjs': spec(
        testBlock(1, 'passes'),
        testBlock(2, 'fails', 'expect(1).toBe(2);'),
        testBlock(3, 'flaky', 'expect(testInfo.retry).toBe(1);'),
      ),
    });
    const env = cliEnv(project, server.url);
    const cli = async (...args: string[]) => {
      const outcome = await startCli(project, env, args).done;
      expect(outcome.stderr, args.join(' ')).not.toContain('evidgate: error');
      return outcome.stdout;
    };
    const playwright = async (args: string[], extra: Record<string, string>) =>
      await run(
        process.execPath,
        [join(project.root, 'node_modules/@playwright/test/cli.js'), 'test', ...args],
        {
          cwd: project.root,
          env: { ...env, ...extra },
        },
      ).catch((failed: { stdout: string }) => failed);

    await playwright(['--list', '--reporter=json'], { PLAYWRIGHT_JSON_OUTPUT_NAME: 'list.json' });
    await cli(
      'manifests',
      'build',
      '--suite-revision',
      revision,
      '--environment-revision-id',
      environmentRevision,
      '--playwright-list',
      'list.json',
      '--out',
      'manifest.json',
    );
    const uploaded = JSON.parse(
      await cli('manifests', 'upload', '--file', 'manifest.json', '--json'),
    ) as { manifest_id: string; manifest_hash: string };
    const created = JSON.parse(
      await cli(
        'runs',
        'create',
        '--manifest-id',
        uploaded.manifest_id,
        '--manifest-hash',
        uploaded.manifest_hash,
        '--idempotency-key',
        'manual-1',
        '--json',
      ),
    ) as { run_id: string };
    await playwright(['--add-reporter=@evidgate/playwright-reporter'], {
      EVIDGATE_RUN_ID: created.run_id,
      EVIDGATE_TARGET_ENV: 'default',
    });
    await cli('events', 'send', '--run', created.run_id);
    await cli(
      'runs',
      'finalize',
      '--run',
      created.run_id,
      '--producer',
      'shard-1',
      '--shard',
      '1',
      '--manifest-hash',
      uploaded.manifest_hash,
    );
    const composed = await runCli(project, server.url);

    const [manual, combined] = server.runs;
    expect(composed.code).toBe(0);
    expect(manual?.finalized).toBe(true);
    expect(Object.keys(shape(manual)).length).toBeGreaterThan(3);
    expect(shape(combined)).toEqual(shape(manual));
    expect(combined?.manifestId).toBe(manual?.manifestId);
  });
});
