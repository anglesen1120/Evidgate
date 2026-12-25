// Runs emitted specs through the real `playwright test` runner: an all-bound script for a
// loopback fixture page must pass, and an unbound step must make the script red at that
// step's position (its later steps never run).
import { execFile } from 'node:child_process';
import { mkdir, mkdtemp, readFile, rm, symlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { bindSteps } from './binding.js';
import { startFixtureApp, type FixtureApp } from './fixtureApp.testing.js';
import { emitScriptBody } from './emitter.js';
import { deriveScriptIdentity } from './scriptId.js';
import { HUGE_CAPS, openSession } from './session.testing.js';
import { writeGeneratedScript } from './writeScript.js';
import type { BoundStep } from './types.js';

const run = promisify(execFile);
const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(here, '../../../..');
const cliRoot = resolve(here, '../../..');
const playwrightBin = join(repoRoot, 'node_modules', '.bin', 'playwright');

const identityInput = {
  orgId: '00000000-0000-7000-8000-000000000009',
  projectId: '00000000-0000-7000-8000-000000000001',
  caseId: '0198a000-0000-7000-8000-000000000002',
  caseVersionNo: 3,
  environmentKey: 'staging',
  environmentRevisionHash: `sha256:${'a'.repeat(64)}`,
};

const pageHtml = `<!doctype html>
<html lang="en">
  <head><title>Fixture</title></head>
  <body>
    <h1>Settings</h1>
    <label for="name">Display name</label>
    <input id="name" data-testid="name-input" />
    <button id="save" type="button"
      onclick="document.getElementById('status').textContent = 'Saved ' + document.getElementById('name').value">Save</button>
    <p id="status" role="status"></p>
    <a href="/done">Finish</a>
  </body>
</html>`;

function greenSteps(): BoundStep[] {
  return [
    { no: 1, title: 'Open the app', state: 'bound', operations: [{ op: 'goto', path: '' }] },
    {
      no: 2,
      title: 'Type a name',
      state: 'bound',
      operations: [
        { op: 'fill', target: { strategy: 'label', value: 'Display name' }, value: 'Ada' },
      ],
    },
    {
      no: 3,
      title: 'Click Save',
      state: 'bound',
      operations: [{ op: 'click', target: { strategy: 'role', value: 'button', name: 'Save' } }],
    },
    {
      no: 4,
      title: 'See the status',
      state: 'bound',
      operations: [
        { op: 'expectVisible', target: { strategy: 'text', value: 'Saved Ada' } },
        {
          op: 'expectValue',
          target: { strategy: 'testid', value: 'name-input' },
          value: 'Ada',
        },
      ],
    },
  ];
}

function redSteps(): BoundStep[] {
  return [
    { no: 1, title: 'Open the app', state: 'bound', operations: [{ op: 'goto', path: '' }] },
    {
      no: 2,
      title: 'Click delete',
      state: 'unbound',
      reason: 'no_candidate',
      operations: [],
    },
    {
      no: 3,
      title: 'Escape to done',
      state: 'bound',
      operations: [{ op: 'click', target: { strategy: 'text', value: 'Finish' } }],
    },
  ];
}

describe('emitted script under playwright test', () => {
  let root: string;
  let app: FixtureApp;

  beforeEach(async () => {
    root = await mkdtemp(join(tmpdir(), 'evidgate-emitted-'));
    app = await startFixtureApp({ '/': pageHtml, '/done': '<!doctype html><h1>Done</h1>' });
  });

  afterEach(async () => {
    await app.close();
    await rm(root, { recursive: true, force: true });
  });

  it('runs a click-first case bound from the real page', async () => {
    const out = join(root, 'out-click');
    await mkdir(out);
    await symlink(join(repoRoot, 'node_modules'), join(root, 'node_modules'));
    const session = await openSession(app.origin, { caps: HUGE_CAPS });
    const steps = [{ no: 1, action: 'Click the Save button', expected: '' }];
    let bound: BoundStep[];
    try {
      bound = await bindSteps(session, steps, HUGE_CAPS);
    } finally {
      await session.close();
    }
    expect(bound[0]?.state).toBe('bound');
    const identity = deriveScriptIdentity({
      ...identityInput,
      body: emitScriptBody({ title: 'Save from a click', baseUrl: app.origin, steps: bound }),
    });
    await writeGeneratedScript(out, identity.scriptId, identity.content);
    const config = join(root, 'playwright-click.config.mjs');
    await writeFile(
      config,
      `export default {\n` +
        `  testDir: './out-click',\n` +
        `  testMatch: '**/*.spec.ts',\n` +
        `  workers: 1,\n` +
        `  reporter: [['list']],\n` +
        `};\n`,
    );
    const result = await run(playwrightBin, ['test', '--config', config], {
      cwd: cliRoot,
      timeout: 120_000,
    });
    expect(result.stdout).toContain('1 passed');
    expect(app.seen[0]).toBe('/');
  }, 120_000);

  it('passes an all-bound script and stays red at an unbound step', async () => {
    const out = join(root, 'out');
    await mkdir(out);
    await symlink(join(repoRoot, 'node_modules'), join(root, 'node_modules'));
    const green = deriveScriptIdentity({
      ...identityInput,
      body: emitScriptBody({
        title: 'Save settings',
        annotationId: '0198a000-0000-7000-8000-000000000003',
        baseUrl: app.origin,
        steps: greenSteps(),
      }),
    });
    const red = deriveScriptIdentity({
      ...identityInput,
      body: emitScriptBody({ title: 'Delete a row', baseUrl: app.origin, steps: redSteps() }),
    });
    await writeGeneratedScript(out, green.scriptId, green.content);
    await writeGeneratedScript(out, red.scriptId, red.content);
    const config = join(root, 'playwright.config.mjs');
    const report = join(root, 'report.json');
    await writeFile(
      config,
      `export default {\n` +
        `  testDir: './out',\n` +
        `  testMatch: '**/*.spec.ts',\n` +
        `  workers: 1,\n` +
        `  reporter: [['json', { outputFile: ${JSON.stringify(report)} }]],\n` +
        `};\n`,
    );

    let exitCode = 0;
    try {
      await run(playwrightBin, ['test', '--config', config], {
        cwd: cliRoot,
        timeout: 120_000,
      });
    } catch (error) {
      exitCode =
        typeof error === 'object' &&
        error !== null &&
        'code' in error &&
        typeof error.code === 'number'
          ? error.code
          : 1;
    }
    expect(exitCode).toBe(1);

    const parsed = JSON.parse(await readFile(report, 'utf8')) as {
      config: { rootDir: string };
      stats: { expected: number; unexpected: number };
      suites: Array<{
        specs: Array<{
          title: string;
          ok: boolean;
          tests: Array<{ results: Array<{ error?: { message?: string } }> }>;
        }>;
      }>;
    };
    expect(parsed.stats.expected).toBe(1);
    expect(parsed.stats.unexpected).toBe(1);
    const specs = parsed.suites.flatMap((suite) => suite.specs);
    expect(specs.find((spec) => spec.title === 'Save settings')?.ok).toBe(true);
    const failed = specs.find((spec) => spec.title === 'Delete a row');
    expect(failed?.ok).toBe(false);
    expect(failed?.tests[0]?.results[0]?.error?.message).toContain(
      'evidgate: step 2 is unbound (no_candidate)',
    );
    // The step after the unbound one (a click on Finish) never ran, so /done was never
    // requested; each spec only opened the root page.
    expect(app.seen).not.toContain('/done');
    expect(app.seen.every((url) => url === '/')).toBe(true);
  }, 120_000);
});
