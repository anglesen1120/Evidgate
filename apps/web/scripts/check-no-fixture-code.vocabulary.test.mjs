// Proofs for the per-value vocabulary exemptions of check-no-fixture-code.mjs: the error-detail
// `reason` words and the export `format` discriminator are exempt only at their own position, and
// any other word there, or the same word elsewhere, is still reported as a fixture leak.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

import { ERROR_DETAIL_REASONS } from './check-no-fixture-code.vocabulary.mjs';

const SCRIPT = fileURLToPath(new URL('./check-no-fixture-code.mjs', import.meta.url));
const CONTRACT = fileURLToPath(new URL('../../../contracts/openapi.yaml', import.meta.url));

/** Runs the real gate over a synthetic corpus holding `document` and a bundle holding `word`. */
async function gate(document, word) {
  const root = await mkdtemp(join(tmpdir(), 'evidgate-vocab-'));
  try {
    const dist = join(root, 'dist');
    const corpus = join(root, 'corpus', 'probe');
    await mkdir(dist, { recursive: true });
    await mkdir(corpus, { recursive: true });
    await writeFile(join(dist, 'main.js'), `export const x = ${JSON.stringify(word)};\n`);
    await writeFile(join(corpus, 'input.json'), JSON.stringify(document));
    return spawnSync(process.execPath, [SCRIPT], {
      encoding: 'utf8',
      env: {
        ...process.env,
        EVIDGATE_WEB_DIST_DIR: dist,
        EVIDGATE_WEB_FIXTURE_DIR: join(root, 'corpus'),
        EVIDGATE_WEB_CONTRACT_FILE: CONTRACT,
      },
    });
  } finally {
    await rm(root, { recursive: true, force: true });
  }
}

const detail = (reason) => ({ body: { error: { details: [{ path: '/steps', reason }] } } });

test('the vocabulary holds exactly the twenty-two documented reason words', () => {
  assert.deepEqual([...ERROR_DETAIL_REASONS].sort(), [
    'ai_credit_exhausted',
    'body_too_large',
    'case_not_found',
    'change_already_pending',
    'checklist_item_retired',
    'code_conflict',
    'duplicate_key',
    'input_state_invalid',
    'invalid_text',
    'output_kind_not_allowed',
    'profile_not_found',
    'profile_quota_exceeded',
    'profile_retired',
    'redaction_blocked',
    'routing_unconfigured',
    'secret_value_detected',
    'size_limit_exceeded',
    'steps_invalid',
    'target_retired',
    'unknown_parent',
    'unsupported_format',
    'value_invalid',
  ]);
});

for (const word of ERROR_DETAIL_REASONS) {
  test(`reason ${word} is exempt under body.error.details[]`, async () => {
    const result = await gate(detail(word), word);
    assert.equal(result.status, 0, result.stderr);
  });
}

test('another reason word under body.error.details[] is still a leak', async () => {
  const word = 'some_other_reason';
  const result = await gate(detail(word), word);
  assert.equal(result.status, 1);
  assert.match(result.stderr, /some_other_reason/);
});

test('an exempt reason word under a reason member elsewhere is still a leak', async () => {
  const result = await gate({ body: { note: { reason: 'duplicate_key' } } }, 'duplicate_key');
  assert.equal(result.status, 1);
  assert.match(result.stderr, /duplicate_key/);
});

const widened = {
  'a nested member': { body: { error: { details: [{ extra: { reason: 'duplicate_key' } }] } } },
  'an array value': { body: { error: { details: [{ reason: ['duplicate_key'] }] } } },
  'a nested array': { body: { error: { details: [[{ reason: 'duplicate_key' }]] } } },
  'a case variant': detail('Duplicate_Key'),
};
for (const [name, document] of Object.entries(widened)) {
  test(`reason under ${name} of body.error.details[] is still a leak`, async () => {
    const word = name === 'a case variant' ? 'Duplicate_Key' : 'duplicate_key';
    const result = await gate(document, word);
    assert.equal(result.status, 1);
  });
}

test('the export format discriminator is exempt, another format value is a leak', async () => {
  const exempt = await gate({ body: { format: 'authoring-import' } }, 'authoring-import');
  assert.equal(exempt.status, 0, exempt.stderr);
  const other = await gate({ body: { format: 'fixture-only-format' } }, 'fixture-only-format');
  assert.equal(other.status, 1);
  assert.match(other.stderr, /fixture-only-format/);
});

for (const kind of ['feature_node', 'checklist_item', 'manual_test_case']) {
  test(`the entity_kind value ${kind} is exempt`, async () => {
    const result = await gate({ body: { entity_kind: kind } }, kind);
    assert.equal(result.status, 0, result.stderr);
  });
}

test('an outcome_code word is exempt, another word or member is still a leak', async () => {
  const exempt = await gate({ body: { outcome_code: 'blocked_no_optin' } }, 'blocked_no_optin');
  assert.equal(exempt.status, 0, exempt.stderr);
  const other = await gate({ body: { outcome_code: 'fixture_only_code' } }, 'fixture_only_code');
  assert.equal(other.status, 1);
  assert.match(other.stderr, /fixture_only_code/);
  const elsewhere = await gate({ body: { note: 'blocked_no_optin' } }, 'blocked_no_optin');
  assert.equal(elsewhere.status, 1);
  assert.match(elsewhere.stderr, /blocked_no_optin/);
});

test('another entity_kind word is still a leak', async () => {
  const other = await gate({ body: { entity_kind: 'fixture_only_kind' } }, 'fixture_only_kind');
  assert.equal(other.status, 1);
  assert.match(other.stderr, /fixture_only_kind/);
});

test('an entity_kind word under another member is still a leak', async () => {
  const other = await gate({ body: { note: 'feature_node' } }, 'feature_node');
  assert.equal(other.status, 1);
  assert.match(other.stderr, /feature_node/);
});

test('checklist_item under target_kind is exempt', async () => {
  const result = await gate(
    { body: { items: [{ target_kind: 'checklist_item' }] } },
    'checklist_item',
  );
  assert.equal(result.status, 0, result.stderr);
});

test('another target_kind value is still a leak', async () => {
  const result = await gate(
    { body: { items: [{ target_kind: 'some_other_kind' }] } },
    'some_other_kind',
  );
  assert.equal(result.status, 1);
  assert.match(result.stderr, /some_other_kind/);
});

for (const role of [
  'Tenant admin',
  'Release approver',
  'Test maintainer',
  'Platform operator',
  'Billing operator',
]) {
  test(`the built-in role name ${role} is exempt under name`, async () => {
    const result = await gate({ body: { items: [{ name: role }] } }, role);
    assert.equal(result.status, 0, result.stderr);
  });
}

test('another fixture name is still a leak', async () => {
  const result = await gate(
    { body: { items: [{ name: 'Fixture only role' }] } },
    'Fixture only role',
  );
  assert.equal(result.status, 1);
  assert.match(result.stderr, /Fixture only role/);
});

test('a built-in role name under another member is still a leak', async () => {
  const result = await gate({ body: { title: 'Tenant admin' } }, 'Tenant admin');
  assert.equal(result.status, 1);
  assert.match(result.stderr, /Tenant admin/);
});

test('sub_category is exempt under kind, another kind word is still a leak', async () => {
  const exempt = await gate({ body: { kind: 'sub_category' } }, 'sub_category');
  assert.equal(exempt.status, 0, exempt.stderr);
  const other = await gate({ body: { kind: 'fixture_only_kind' } }, 'fixture_only_kind');
  assert.equal(other.status, 1);
  assert.match(other.stderr, /fixture_only_kind/);
  const elsewhere = await gate({ body: { title: 'sub_category' } }, 'sub_category');
  assert.equal(elsewhere.status, 1);
});

test('the input upload words are exempt under their members only', async () => {
  const pdf = { body: { kinds: [{ media_types: ['application/pdf'] }] } };
  const exempt = await gate(pdf, 'application/pdf');
  assert.equal(exempt.status, 0, exempt.stderr);
  for (const [member, word] of [
    ['kind', 'requirement_document'],
    ['failure_code', 'secret_rejected'],
  ]) {
    const inPlace = await gate({ body: { [member]: word } }, word);
    assert.equal(inPlace.status, 0, inPlace.stderr);
    const elsewhere = await gate({ body: { note: word } }, word);
    assert.equal(elsewhere.status, 1);
  }
  const other = await gate(
    { body: { media_type: 'application/x-fixture' } },
    'application/x-fixture',
  );
  assert.equal(other.status, 1);
});

test('default_template is exempt under source, the same word or another one elsewhere is a leak', async () => {
  const exempt = await gate({ body: { source: 'default_template' } }, 'default_template');
  assert.equal(exempt.status, 0, exempt.stderr);
  const elsewhere = await gate({ body: { title: 'default_template' } }, 'default_template');
  assert.equal(elsewhere.status, 1);
  const other = await gate({ body: { source: 'fixture_only_source' } }, 'fixture_only_source');
  assert.equal(other.status, 1);
  assert.match(other.stderr, /fixture_only_source/);
});
