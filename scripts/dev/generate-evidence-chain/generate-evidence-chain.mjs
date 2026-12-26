// Supporting program of scripts/dev/generate-evidence-chain.sh, which documents the stack it
// needs. Through the HTTP API of a running dev stack it seeds a fresh project, runs the built
// `evidgate generate` against a loopback fixture app, once without and once with the project's
// screenshot policy row, and checks what the server holds afterwards.
//
// The CLI needs no switch to reach the fixture: the environment's stored base URL is a
// loopback http origin, which the server answers as the only allowed origin of the run.
//
// Prints `==STEP <name> rc=<n>` per step and `DONE` at the end; exit 1 on any failed step.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { access, mkdir, mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { isAbsolute, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  awaitCleanFiles,
  checkOutlines,
  checkRegistered,
  checkScreenshots,
  loadOutlineValidator,
  OUTLINE_COUNT,
} from './evidence-checks.mjs';
import { CASE_STEPS, startFixture } from './fixture-app.mjs';
import { MemberApi } from './member-api.mjs';

/** The organization `seed-dev` creates (src/Evidgate.Migrator/DevSeed.cs). */
const DEV_ORG = '0198a000-0000-7000-8000-00000000d001';
const ENVIRONMENT = 'proof-loopback';
const CLI_TIMEOUT_MS = 300_000;
const root = resolve(fileURLToPath(new URL('../../..', import.meta.url)));

async function step(name, work) {
  try {
    const result = await work();
    console.log(`==STEP ${name} rc=0`);
    return result;
  } catch (error) {
    console.log(`==STEP ${name} rc=1`);
    throw new Error(`${name}: ${error.message}`, { cause: error });
  }
}

/** A project of this run only, so no earlier run's policy row or files can answer for it. */
async function createProject(member) {
  const suffix = randomBytes(4).toString('hex');
  const project = await member.create(`/v1/orgs/${DEV_ORG}/projects`, {
    name: `Generate evidence proof ${suffix}`,
    slug: `genproof-${suffix}`,
  });
  return project.id;
}

async function createChecklistItem(member, projectId) {
  const base = `/v1/projects/${projectId}/authoring`;
  // A checklist item hangs off a category, the third level of the tree.
  let parent = null;
  for (const kind of ['module', 'feature', 'category']) {
    const node = await member.create(`${base}/nodes`, {
      parent_id: parent,
      kind,
      title: `Settings ${kind}`,
    });
    parent = node.node_id;
  }
  const item = await member.create(`${base}/checklist-items`, {
    node_id: parent,
    title: 'Profile settings can be saved',
    priority: 'medium',
  });
  return item.item_id;
}

async function approvedCase(member, projectId, itemId, title) {
  const base = `/v1/projects/${projectId}/authoring/manual-cases`;
  const created = await member.create(base, {
    checklist_item_id: itemId,
    title,
    steps: CASE_STEPS,
    priority: 'medium',
  });
  const moved = await member.create(
    `${base}/${created.case_id}/state`,
    { state: 'approved' },
    { status: 200, headers: { 'If-Match': `"${created.version}"` } },
  );
  assert.equal(moved.state, 'approved');
  return created.case_id;
}

async function createEnvironment(member, projectId, origin) {
  const path = `/v1/projects/${projectId}/environments/${ENVIRONMENT}/revisions`;
  await member.create(path, { base_urls: { web: origin }, dependency_versions: {} });
}

async function createToken(member, projectId) {
  const created = await member.request('POST', `/v1/projects/${projectId}/api-tokens`, {
    body: {
      name: 'generate evidence proof',
      permissions: ['script:generate'],
      expires_at: new Date(Date.now() + 3_600_000).toISOString(),
    },
    status: [200, 201],
  });
  return created.token;
}

async function enableScreenshots(member, projectId) {
  await member.request('PUT', `/v1/projects/${projectId}/artifact-kind-policy/screenshot`, {
    body: {
      max_bytes: 5 * 1024 * 1024,
      media_types: ['image/png'],
      default_sensitivity: 'sensitive',
      capture_enabled: true,
      reject_on_secret: false,
    },
    status: 200,
  });
}

/** The CLI in a child that inherits no stack secret; only the project token reaches it. */
function runCli(args, env) {
  const child = spawn(process.execPath, [join(root, 'packages/cli/dist/bin.js'), ...args], {
    cwd: root,
    env,
    stdio: ['ignore', 'pipe', 'pipe'],
    timeout: CLI_TIMEOUT_MS,
  });
  let stdout = '';
  let stderr = '';
  child.stdout.setEncoding('utf8').on('data', (chunk) => (stdout += chunk));
  child.stderr.setEncoding('utf8').on('data', (chunk) => (stderr += chunk));
  return new Promise((done, reject) => {
    child.once('error', reject);
    child.once('close', (code, signal) => done({ code, signal, stdout, stderr }));
  });
}

async function generate(run, caseId) {
  const env = {
    PATH: process.env.PATH,
    HOME: process.env.HOME,
    TMPDIR: process.env.TMPDIR,
    PLAYWRIGHT_BROWSERS_PATH: process.env.PLAYWRIGHT_BROWSERS_PATH,
    EVIDGATE_API_URL: run.apiUrl,
    EVIDGATE_PROJECT: run.projectId,
    EVIDGATE_API_TOKEN: run.token,
    EVIDGATE_CACHE_DIR: join(run.work, 'cache'),
  };
  const outDir = join(run.work, caseId);
  await mkdir(outDir, { recursive: true });
  const result = await runCli(
    ['generate', '--case', caseId, '--env', ENVIRONMENT, '--out', outDir, '--json'],
    env,
  );
  const printable = result.stderr.replaceAll(run.token, '[token]');
  assert.equal(result.code, 0, `evidgate generate exited ${result.code}: ${printable}`);
  const summary = JSON.parse(result.stdout.trim().split('\n').at(-1));
  const { bound, unbound, not_applicable: notApplicable, evidence } = summary;
  const counts = JSON.stringify({ bound, unbound, notApplicable, evidence });
  assert.equal(bound, CASE_STEPS.length, `not every step bound: ${counts}`);
  assert.equal(evidence.failed + evidence.skipped, 0, `evidence was left out: ${counts}`);
  await access(isAbsolute(summary.file) ? summary.file : join(root, summary.file));
  return summary;
}

/** One CLI run and the server state it left; `screenshots` says what the project allows. */
async function proveRun(run, { label, caseId, screenshots }) {
  const summary = await step(`generate_${label}`, async () => {
    const result = await generate(run, caseId);
    const { stored } = result.evidence;
    // Outlines alone without the row; with it, the screenshots come on top.
    if (screenshots) assert.ok(stored > OUTLINE_COUNT, `no screenshot was stored: ${stored} files`);
    else assert.equal(stored, OUTLINE_COUNT, `stored ${stored} files, not only the outlines`);
    return result;
  });
  await step(`registered_${label}`, () =>
    checkRegistered(run.member, {
      projectId: run.projectId,
      caseId,
      environmentKey: ENVIRONMENT,
      summary,
    }),
  );
  const items = await step(`scan_clean_${label}`, () =>
    awaitCleanFiles(run.member, {
      projectId: run.projectId,
      scriptId: summary.script_id,
      count: summary.evidence.stored,
    }),
  );
  await step(`outlines_${label}`, () => checkOutlines(run.member, items, run.outlines));
  await step(`screenshots_${label}`, async () => {
    if (screenshots) return checkScreenshots(run.member, items);
    assert.equal(items.filter((item) => item.kind === 'screenshot').length, 0);
  });
}

async function prove(apiUrl, secret, work, origin) {
  const member = new MemberApi(apiUrl, DEV_ORG);
  const outlines = await step('load_schema', () => loadOutlineValidator(root));
  await step('sign_in', () => member.signIn(secret));
  const projectId = await step('project', () => createProject(member));
  const itemId = await step('checklist_item', () => createChecklistItem(member, projectId));
  await step('environment', () => createEnvironment(member, projectId, origin));
  const token = await step('api_token', () => createToken(member, projectId));
  const run = { apiUrl, member, projectId, token, work, outlines };

  const plain = await step('case_without_row', () =>
    approvedCase(member, projectId, itemId, 'Save settings, outlines only'),
  );
  await proveRun(run, { label: 'without_row', caseId: plain, screenshots: false });

  await step('screenshot_row', () => enableScreenshots(member, projectId));
  const pictured = await step('case_with_row', () =>
    approvedCase(member, projectId, itemId, 'Save settings, with screenshots'),
  );
  await proveRun(run, { label: 'with_row', caseId: pictured, screenshots: true });
}

async function main() {
  const apiUrl = process.env.EVIDGATE_PROOF_API_URL ?? 'http://127.0.0.1:8080';
  assert.match(apiUrl, /^http:\/\/(127\.0\.0\.1|localhost)(:\d+)?$/, 'loopback http only');
  const secret = process.env.EVIDGATE__DEVLOGIN__SECRET;
  assert.ok(secret, 'EVIDGATE__DEVLOGIN__SECRET is not set');
  const work = await mkdtemp(join(tmpdir(), 'evidgate-generate-proof-'));
  const fixture = await startFixture();
  try {
    await prove(apiUrl, secret, work, fixture.origin);
  } finally {
    await fixture.stop();
    await rm(work, { recursive: true, force: true });
  }
}

try {
  await main();
} catch (error) {
  console.error(`generate-evidence-chain: ${error.message}`);
  process.exitCode = 1;
}
console.log('DONE');
