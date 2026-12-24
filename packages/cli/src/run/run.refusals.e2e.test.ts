// What `evidgate run` refuses, and how far it got when it did; then the selections it accepts.
import { readdir } from 'node:fs/promises';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';

import { startFakeServer, type FakeServer } from './fakeServer.testing.js';
import {
  createProject,
  removeProject,
  runCli,
  spec,
  testBlock,
  type Project,
} from './project.testing.js';

const scriptA = '55555555-5555-4555-8555-555555555551';
const scriptB = '55555555-5555-4555-8555-555555555552';
const unknownScript = '55555555-5555-4555-8555-555555555559';
const shellTitle = 'cost $(whoami); echo "x" && y | `z`';
const config = `export default { testDir: './e2e' };`;

function files(): Record<string, string> {
  return {
    'playwright.config.mjs': config,
    'e2e/a.spec.mjs': `// evidgate.script: ${scriptA}\n${spec(testBlock(1, shellTitle), testBlock(2, 'two'))}`,
    'e2e/b.spec.mjs': `// evidgate.script: ${scriptB}\n${spec(testBlock(3, 'three'))}`,
  };
}

/** Where the requests of one invocation went, without ids. */
function routes(server: FakeServer): string[] {
  return server.requests.map(
    (request) => `${request.method} ${request.path.split('/').at(-1) ?? ''}`,
  );
}

let server: FakeServer;
const projects: Project[] = [];

async function project(
  extra: Record<string, string> = {},
  options: Parameters<typeof createProject>[1] = {},
): Promise<Project> {
  const created = await createProject({ ...files(), ...extra }, options);
  projects.push(created);
  return created;
}

beforeAll(async () => {
  server = await startFakeServer(3);
});

afterAll(async () => {
  await server.close();
  await Promise.all(projects.map(removeProject));
});

beforeEach(() => {
  server.requests.length = 0;
  server.runs.length = 0;
  server.faults.create = undefined;
  server.faults.events = undefined;
});

// Each case starts Playwright at least once.
describe('run refusals before any request', { timeout: 60_000 }, () => {
  it.each([
    ['usage', ['--environment-revision', 'x'], {}],
    ['usage', ['--grep', 'a', '--grep', 'b'], {}],
    ['usage', ['--script', 'not-a-uuid'], {}],
    ['missing_config', [], { EVIDGATE_DEV_TOKEN: '' }],
    ['dev_token_refused', [], { EVIDGATE_ENV: 'prod' }],
    ['invalid_config', [], { EVIDGATE_TARGET_ENV: 'Not Valid' }],
    ['config_missing', ['--config', 'nowhere.config.ts'], {}],
    ['script_not_selected', ['--grep', 'no test has this title'], {}],
    ['script_not_selected', ['--script', unknownScript], {}],
  ])('Run_%s_%j_RefusesWithoutARequest', async (code, args, env) => {
    const outcome = await runCli(await project(), server.url, args, env);

    expect(outcome.stderr).toContain(`evidgate: error ${code}:`);
    expect(outcome.code).toBe(3);
    expect(server.requests).toEqual([]);
  });

  it('Run_NoInstalledPlaywright_RefusesPlaywrightMissing', async () => {
    const bare = await project({}, { install: false });

    const outcome = await runCli(bare, server.url);

    expect(outcome.stderr).toContain('evidgate: error playwright_missing:');
    expect(outcome.code).toBe(3);
    expect(server.requests).toEqual([]);
  });

  it('Run_PlaywrightOlderThanSupported_RefusesBeforeAnyRequest', async () => {
    const old = await mkdtemp(join(tmpdir(), 'evidgate-old-playwright-'));
    try {
      await writeFile(join(old, 'package.json'), '{"name":"@playwright/test","version":"1.62.0"}');

      const outcome = await runCli(await project({}, { playwright: old }), server.url);

      expect(outcome.stderr).toContain('evidgate: error playwright_missing:');
      expect(outcome.stderr).toContain('1.62.0');
      expect(server.requests).toEqual([]);
    } finally {
      await rm(old, { recursive: true, force: true });
    }
  });

  it('Run_ShardedConfig_RefusesInvalidConfig', async () => {
    const sharded = await project({
      'playwright.config.mjs': `export default { testDir: './e2e', shard: { current: 1, total: 2 } };`,
    });

    const outcome = await runCli(sharded, server.url);

    expect(outcome.stderr).toContain('evidgate: error invalid_config:');
    expect(server.requests).toEqual([]);
  });
});

describe('run refusals from the manifest on', { timeout: 60_000 }, () => {
  it('Run_TestWithoutCaseId_RefusesBeforeTheUpload', async () => {
    const unmapped = await project({
      'e2e/c.spec.mjs': `import { test } from '@playwright/test';\ntest('no id', () => {});\n`,
    });

    const outcome = await runCli(unmapped, server.url);

    expect(outcome.stderr).toContain('evidgate: error manifest_invalid_local:');
    expect(routes(server)).toEqual(['POST token', 'GET execution-plan']);
  });

  it.each([
    ['run_not_created', 'invalid-body' as const],
    ['run_mismatch', 'not-queued' as const],
  ])('Run_CreateAnswers_%s_AndRunsNoTest', async (code, fault) => {
    server.faults.create = fault;

    const outcome = await runCli(await project(), server.url);

    expect(outcome.stderr).toContain(`evidgate: error ${code}:`);
    expect(outcome.code).toBe(3);
    expect(routes(server).at(-1)).toBe('POST runs');
  });

  it('Run_EventOutsideThePlan_KeepsSpoolAndPointerWithoutRetry', async () => {
    server.faults.events = 'unknown-key';
    const current = await project();

    const outcome = await runCli(current, server.url);

    expect(outcome.stderr).toContain('evidgate: error unknown_execution_key:');
    expect(outcome.code).toBe(3);
    expect(routes(server).filter((route) => route === 'POST events')).toHaveLength(1);
    const left = await readdir(current.spoolDir, { recursive: true });
    expect(left.filter((path) => path.endsWith('pointer.json'))).toHaveLength(1);
    expect(left.some((path) => path.endsWith('.jsonl'))).toBe(true);
  });
});

describe('run selections', { timeout: 60_000 }, () => {
  it('Run_Grep_ReachesPlaywrightLiterallyAndSaysSubset', async () => {
    const literal = shellTitle.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

    const outcome = await runCli(await project(), server.url, ['--grep', literal, '--json']);

    expect(outcome.code).toBe(0);
    const report = JSON.parse(outcome.stdout) as Record<string, unknown>;
    expect(report).toMatchObject({
      tests: 1,
      passed: 1,
      origin: 'local',
      resumed: false,
      selected: 1,
      planned: 3,
      subset: true,
    });
  });

  it('Run_Script_RunsOnlyItsFileAndSendsNoReleaseOrRef', async () => {
    const outcome = await runCli(await project(), server.url, ['--script', scriptB]);

    expect(outcome.code).toBe(0);
    expect(outcome.stdout).toContain('tests=1 ');
    expect(outcome.stdout).toContain('origin=local selected=1/3 (subset)');
    const create = server.requests.find((request) => request.path.endsWith('/runs'));
    expect(JSON.parse(create?.body.toString('utf8') ?? '{}')).toEqual({
      manifest_id: server.runs[0]?.manifestId,
      origin: 'local',
    });
  });

  it('Run_ReporterAlreadyConfigured_RecordsEachTestOnce', async () => {
    const configured = await project({
      'playwright.config.mjs': `export default { testDir: './e2e', reporter: [['@evidgate/playwright-reporter']] };`,
    });

    const outcome = await runCli(configured, server.url);

    expect(outcome.stderr).not.toContain('evidgate: error');
    expect(outcome.stdout).toContain('tests=3 passed=3 ');
    const finished = server.runs[0]?.events.filter((event) => event.type === 'test.finished');
    expect(finished).toHaveLength(3);
  });
});
