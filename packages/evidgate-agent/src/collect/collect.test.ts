// Admission of untrusted attachment requests: paths, links, kinds and sizes are decided against
// the job's artifact policy before a byte is read, and a refused request is skipped with a code.
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdir, rename, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { artifactKindMaxBytes } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { collectArtifacts } from './collect.js';
import { createWorld, uploadUrlAnswer } from './collect.testing.js';
import { checkSizePolicy } from './policy.js';

function digestOf(text: string): string {
  return `sha256:${createHash('sha256').update(text).digest('hex')}`;
}

describe('collectArtifacts', () => {
  it('uploads_one_admitted_request_and_reports_its_artifact_id', async () => {
    const world = await createWorld({ attemptOffset: 2 });
    const container = await world.writeCheckout('test-results/trace.zip', 'trace-bytes');
    const placeholder = await world.request(container, { kind: 'trace' });

    const collection = await collectArtifacts(world.input());

    const outcome = collection.artifacts.get(placeholder);
    expect(outcome).toBeDefined();
    expect('artifactId' in (outcome ?? {})).toBe(true);
    expect(collection.violations).toBe(0);
    expect(world.server.calls.map((call) => call.method)).toEqual(['POST', 'PUT', 'POST']);
    const [mint] = world.server.calls;
    expect(mint?.json).toEqual({
      run_id: '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8',
      producer_id: 'shard-1',
      execution_key: 'a3'.repeat(32),
      attempt_no: 3,
      kind: 'trace',
      media_type: 'application/zip',
      bytes: 11,
      sha256: digestOf('trace-bytes'),
    });
    expect(world.logWithCode('attachment_skipped')).toEqual([]);
  });

  it('refuses_a_link_to_a_file_outside_the_checkout', async () => {
    const world = await createWorld();
    const outside = join(world.root, 'outside');
    await mkdir(outside, { recursive: true });
    await writeFile(join(outside, 'secret.png'), 'outside-bytes');
    await mkdir(world.hostPath('test-results'), { recursive: true });
    await symlink(join(outside, 'secret.png'), world.hostPath('test-results/escape.png'));
    const placeholder = await world.request('/workspace/checkout/test-results/escape.png', {
      kind: 'screenshot',
      mediaType: 'image/png',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'path_link' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
    expect(world.logWithCode('path_link')).toEqual([
      expect.objectContaining({
        event: 'attachment_skipped',
        code: 'path_link',
        name: 'escape.png',
      }),
    ]);
  });

  // The parent component must be checked on its own: an open of the final component alone would
  // follow this link and upload the outside file.
  it('refuses_a_link_in_a_parent_directory', async () => {
    const world = await createWorld();
    const outside = join(world.root, 'outside');
    await mkdir(outside, { recursive: true });
    await mkdir(world.hostPath('test-results'), { recursive: true });
    await writeFile(join(outside, 'parent-escape.png'), 'outside-bytes');
    await symlink(outside, world.hostPath('test-results/linked'));
    const placeholder = await world.request(
      '/workspace/checkout/test-results/linked/parent-escape.png',
      {
        kind: 'screenshot',
        mediaType: 'image/png',
      },
    );

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'path_link' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
  });

  it('refuses_a_checkout_path_that_escapes_with_dotdot', async () => {
    const world = await createWorld();
    const placeholder = await world.request('/workspace/checkout/test-results/../../etc/passwd', {
      kind: 'trace',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'path_refused' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
  });

  it('refuses_a_path_outside_the_allow_list', async () => {
    const world = await createWorld({ allowPaths: ['playwright-report'] });
    const container = await world.writeCheckout('test-results/trace.zip', 'trace-bytes');
    const placeholder = await world.request(container, { kind: 'trace' });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'path_outside_allowlist' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
    expect(world.logWithCode('path_outside_allowlist')[0]).toEqual(
      expect.objectContaining({ name: 'trace.zip' }),
    );
  });

  it('refuses_a_named_pipe', async () => {
    const world = await createWorld();
    await mkdir(world.hostPath('test-results'), { recursive: true });
    execFileSync('mkfifo', [world.hostPath('test-results/pipe.png')]);
    const placeholder = await world.request('/workspace/checkout/test-results/pipe.png', {
      kind: 'screenshot',
      mediaType: 'image/png',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'path_not_regular' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
  });

  it('refuses_a_file_swapped_after_the_check', async () => {
    const world = await createWorld();
    const content = 'trace-bytes';
    const container = await world.writeCheckout('test-results/swap.zip', content);
    const placeholder = await world.request(container, { kind: 'trace' });
    world.server.override((call) => {
      if (!call.url.endsWith('/artifacts/upload-url')) return undefined;
      return (async (): Promise<Response> => {
        const host = world.hostPath('test-results/swap.zip');
        // A new inode written while the checked one is still linked, then renamed over the path.
        await writeFile(`${host}.new`, 'replaced-bytes');
        await rename(`${host}.new`, host);
        return new Response(
          JSON.stringify(
            uploadUrlAnswer({
              artifactId: '11111111-1111-4111-8111-111111111111',
              bytes: content.length,
              sensitivity: 'normal',
              sha256: digestOf(content),
            }),
          ),
          { status: 201, headers: { 'content-type': 'application/json' } },
        );
      })();
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'upload_path_refused' });
    expect(world.server.calls.map((call) => call.method)).toEqual(['POST']);
    expect(world.logWithCode('upload_path_refused')[0]).toEqual(
      expect.objectContaining({ name: 'swap.zip' }),
    );
  });

  it('skips_a_file_one_byte_over_the_policy_cap', async () => {
    const world = await createWorld({ maxBytes: 10 });
    const content = 'trace-bytes';
    const container = await world.writeCheckout('test-results/trace.zip', content);
    const placeholder = await world.request(container, { kind: 'trace' });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'over_max_bytes' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
    expect(world.logWithCode('over_max_bytes')[0]).toEqual(
      expect.objectContaining({ name: 'trace.zip' }),
    );
  });

  it('uploads_a_file_exactly_at_the_policy_cap', async () => {
    const world = await createWorld({ maxBytes: 11 });
    const container = await world.writeCheckout('test-results/trace.zip', 'trace-bytes');
    const placeholder = await world.request(container, { kind: 'trace' });

    const collection = await collectArtifacts(world.input());

    const outcome = collection.artifacts.get(placeholder);
    expect(outcome !== undefined && 'artifactId' in outcome).toBe(true);
    expect(collection.violations).toBe(0);
  });

  it('skips_a_kind_the_claim_switched_off', async () => {
    const world = await createWorld({ disabledKinds: ['screenshot'] });
    const container = await world.writeCheckout('test-results/shot.png', 'png-bytes');
    const placeholder = await world.request(container, {
      kind: 'screenshot',
      mediaType: 'image/png',
    });

    const denied = await collectArtifacts(world.input());

    expect(denied.artifacts.get(placeholder)).toEqual({ skipped: 'kind_disabled' });
    expect(denied.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
    const base = world.input();
    const control = await collectArtifacts(
      world.input({ claim: { ...base.claim, disabledKinds: [] } }),
    );
    expect(control.artifacts.get(placeholder)).toHaveProperty('artifactId');
  });

  it('skips_a_kind_the_policy_does_not_name', async () => {
    const world = await createWorld({ kinds: ['trace'] });
    const container = await world.writeCheckout('test-results/shot.png', 'png-bytes');
    const placeholder = await world.request(container, {
      kind: 'screenshot',
      mediaType: 'image/png',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: 'kind_not_allowed' });
    expect(collection.violations).toBe(1);
    expect(world.server.calls).toEqual([]);
  });

  it('delivers_the_page_outline_wherever_the_plan_collects_traces', async () => {
    const world = await createWorld({ kinds: ['trace'] });
    const container = await world.writeCheckout('test-results/a11y.json', '{"nodes":[]}');
    const placeholder = await world.request(container, {
      kind: 'a11y_snapshot',
      mediaType: 'application/json',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toHaveProperty('artifactId');
    expect(collection.violations).toBe(0);
    expect(world.server.calls[0]?.json).toMatchObject({
      kind: 'a11y_snapshot',
      media_type: 'application/json',
    });
  });

  it.each([
    ['kind_not_allowed', { kinds: ['screenshot' as const] }],
    ['kind_disabled', { kinds: ['trace' as const], disabledKinds: ['a11y_snapshot'] }],
  ])('refuses_the_page_outline_as_%s', async (code, options) => {
    const world = await createWorld(options);
    const container = await world.writeCheckout('test-results/a11y.json', '{"nodes":[]}');
    const placeholder = await world.request(container, {
      kind: 'a11y_snapshot',
      mediaType: 'application/json',
    });

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.get(placeholder)).toEqual({ skipped: code });
    expect(world.server.calls).toEqual([]);
  });

  it('holds_the_page_outline_to_its_256_kib_cap', async () => {
    const plan = (await createWorld({ maxBytes: 1_000_000 })).input().plan;

    expect(checkSizePolicy(262_144, 'a11y_snapshot', plan)).toBeUndefined();
    expect(checkSizePolicy(262_145, 'a11y_snapshot', plan)).toMatchObject({
      code: 'over_kind_cap',
    });
  });

  it('checks_the_cli_kind_cap_beyond_the_policy_cap', async () => {
    const screenshotCap = artifactKindMaxBytes.screenshot;
    expect(screenshotCap).toBeDefined();
    const cap = screenshotCap ?? 0;
    const world = await createWorld({ maxBytes: cap + 10 });
    const plan = world.input().plan;
    expect(checkSizePolicy(cap + 1, 'screenshot', plan)).toMatchObject({
      code: 'over_kind_cap',
      violation: true,
    });
    expect(checkSizePolicy(cap, 'screenshot', plan)).toBeUndefined();
  });

  it('bounds_the_requests_at_one_thousand_with_one_excess_log', async () => {
    const world = await createWorld();
    const placeholderOf = (index: number): string =>
      `00000000-0000-4000-8000-${index.toString().padStart(12, '0')}`;
    for (let index = 0; index <= 1000; index += 1) {
      await world.writeRawRequest(
        `r${index.toString().padStart(4, '0')}.json`,
        JSON.stringify({
          protocol: 'evidgate.attachment-request.v1',
          placeholderId: placeholderOf(index),
          runId: '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8',
          producerId: 'shard-1',
          executionKey: 'a3'.repeat(32),
          attemptNo: 1,
          kind: 'raw_report',
          mediaType: 'application/json',
          file: `/workspace/checkout/test-results/r${String(index)}.json`,
        }),
      );
    }

    const collection = await collectArtifacts(world.input());

    expect(collection.artifacts.size).toBe(1000);
    const missing = Array.from({ length: 1001 }, (_value, index) => placeholderOf(index)).filter(
      (placeholder) => !collection.artifacts.has(placeholder),
    );
    expect(missing).toHaveLength(1);
    expect(collection.violations).toBe(1000);
    expect(world.server.calls).toEqual([]);
    expect(world.logNamed('attachment_requests_excess')).toEqual([
      expect.objectContaining({ event: 'attachment_requests_excess', count: 1 }),
    ]);
    expect(world.logWithCode('kind_refused')).toHaveLength(1000);
  });
});
