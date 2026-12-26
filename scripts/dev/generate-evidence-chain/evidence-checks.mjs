// What one `generate` run must have left on the server: the registered script, its page
// outlines on the right steps, screenshots only where the project asked for them, every file
// scanned clean, downloadable, and free of the fixture's canaries.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import Ajv2020 from 'ajv/dist/2020.js';

import { CANARIES, CANARY_MARK, CASE_STEPS } from './fixture-app.mjs';

const SCAN_TIMEOUT_MS = 180_000;
const SCAN_POLL_MS = 1_000;
const MAX_SCREENSHOTS = 10;
/** Steps 1 and 2 are taken on the home page; 3 and 4 see two states of the settings page. */
const OUTLINE_STEPS = [[1, 2], [3], [4]];
const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);

export async function loadOutlineValidator(root) {
  const path = join(root, 'contracts', 'evidence', 'a11y-snapshot.v1.json');
  const schema = JSON.parse(await readFile(path, 'utf8'));
  const validate = new Ajv2020({ strict: false, allErrors: true }).compile(schema);
  return { validate, maxBytes: schema['x-max-bytes'] };
}

export async function checkRegistered(member, { projectId, caseId, environmentKey, summary }) {
  const script = await member.get(
    `/v1/projects/${projectId}/generated-scripts/${summary.script_id}`,
  );
  assert.equal(script.manual_case.id, caseId, 'the registered script names another case');
  assert.equal(script.environment_key, environmentKey);
  assert.equal(script.content_hash, summary.content_hash);
  assert.equal(script.state, 'draft');
  // The server does not take the client's word for lint and has no linter of its own.
  assert.equal(script.lint_state, 'unavailable');
}

/** The listed files once every one of them has a clean scan verdict. */
export async function awaitCleanFiles(member, { projectId, scriptId, count }) {
  const path = `/v1/projects/${projectId}/generated-scripts/${scriptId}/artifacts`;
  const endsAt = Date.now() + SCAN_TIMEOUT_MS;
  for (;;) {
    const { items } = await member.get(path);
    assert.equal(items.length, count, `listed files: ${items.length}, expected ${count}`);
    const flagged = items.filter((item) => item.scan_state === 'flagged');
    assert.equal(flagged.length, 0, 'a stored file was flagged by the secret scan');
    if (items.every((item) => item.scan_state === 'clean')) return items;
    assert.ok(Date.now() < endsAt, 'the secret scan did not finish (is the Worker running?)');
    await delay(SCAN_POLL_MS);
  }
}

async function download(member, item) {
  const { download_url: url } = await member.get(`/v1/artifacts/${item.artifact_id}/download-url`);
  // The URL is itself the credential: it goes to the store only and is never printed.
  const response = await fetch(url, { redirect: 'error', signal: AbortSignal.timeout(30_000) });
  assert.equal(response.status, 200, `downloading a ${item.kind} answered ${response.status}`);
  const bytes = Buffer.from(await response.arrayBuffer());
  assert.equal(bytes.length, item.bytes, `a ${item.kind} download differs from the listed length`);
  return bytes;
}

function assertListed(item, mediaType) {
  assert.equal(item.media_type, mediaType);
  assert.equal(item.state, 'ready');
  assert.equal(item.content_gated, false);
  assert.equal(item.unavailable_reason, null);
}

function assertNoCanary(text) {
  for (const [name, value] of Object.entries(CANARIES)) {
    assert.ok(!text.includes(value), `an outline carries the ${name} canary`);
  }
  assert.ok(!text.includes(CANARY_MARK), 'an outline carries part of a canary');
}

export async function checkOutlines(member, items, { validate, maxBytes }) {
  const outlines = items.filter((item) => item.kind === 'a11y_snapshot');
  const steps = outlines.map((item) => item.step_nos).sort((a, b) => a[0] - b[0]);
  assert.deepEqual(steps, OUTLINE_STEPS, 'the outlines do not name the bound steps');
  const names = new Set();
  for (const item of outlines) {
    assertListed(item, 'application/json');
    const bytes = await download(member, item);
    assert.ok(bytes.length <= maxBytes, 'an outline is larger than the contract allows');
    const text = bytes.toString('utf8');
    const outline = JSON.parse(text);
    assert.ok(
      validate(outline),
      `an outline breaks its schema: ${JSON.stringify(validate.errors)}`,
    );
    assert.ok(outline.nodes.length > 0, 'an outline is empty');
    assertNoCanary(text);
    for (const node of outline.nodes) names.add(node.name);
  }
  // An outline that lost every name would hold no canary either.
  for (const expected of ['Profile settings', 'Display name', 'Save']) {
    assert.ok(names.has(expected), `no outline names "${expected}"`);
  }
}

export async function checkScreenshots(member, items) {
  const screenshots = items.filter((item) => item.kind === 'screenshot');
  assert.ok(screenshots.length >= 1, 'no screenshot was stored although the project allows it');
  assert.ok(screenshots.length <= MAX_SCREENSHOTS, 'more screenshots than one run may take');
  const covered = new Set(screenshots.flatMap((item) => item.step_nos));
  const every = CASE_STEPS.map((step) => step.no);
  assert.deepEqual(
    [...covered].sort((a, b) => a - b),
    every,
    'screenshots miss bound steps',
  );
  for (const item of screenshots) {
    assertListed(item, 'image/png');
    const bytes = await download(member, item);
    assert.ok(bytes.subarray(0, 8).equals(PNG_SIGNATURE), 'a screenshot is not a PNG');
  }
}

export const OUTLINE_COUNT = OUTLINE_STEPS.length;
