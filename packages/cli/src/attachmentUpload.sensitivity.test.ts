// The uploader surface a job runner uses: a raised sensitivity travels in the upload-url body
// with its own idempotency key, and an answer that does not confirm it stops before the PUT.
import { describe, expect, it } from 'vitest';

import type { Bearer } from './bearer.js';
import {
  artifactId,
  digestOfFile,
  harness,
  input,
  json,
  readyBody,
  rejection,
  uploadUrlBody,
  useAttachmentUploadSpec,
} from './attachmentUpload.testing.js';
import { createAttachmentUploader, type AttachmentUploader } from './attachmentUpload.js';
import { deriveUploadUrlIdempotencyKey } from './uploadKeys.js';

const apiUrl = 'http://127.0.0.1:9';
// Assembled at runtime so no token-shaped literal is stored in the spec.
const sentToken = ['attach', 'sens', 'token'].join('-');

function serverUploader(
  serverFetch: typeof fetch,
  dirs: readonly string[],
  root: string,
): AttachmentUploader {
  const bearer: Bearer = {
    token: () => Promise.resolve(sentToken),
    refused: () => Promise.resolve(),
  };
  return createAttachmentUploader({
    env: {},
    dirs,
    cwd: root,
    fetch: serverFetch,
    sleep: () => Promise.resolve(),
    now: () => 1_000,
    server: { apiUrl, bearer },
  });
}

describe('createAttachmentUploader sensitivity', () => {
  let root = '';
  const { attachment } = useAttachmentUploadSpec((directory) => {
    root = directory;
  });

  it('carries_the_sensitivity_in_the_body_with_its_own_idempotency_key_and_puts', async () => {
    const { path, content } = await attachment('trace.zip');
    const digest = await digestOfFile(path);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(digest.bytes));
      return json(201, { ...uploadUrlBody(digest), sensitivity: 'sensitive' });
    });
    const uploader = serverUploader(store.fetch, [root], root);

    const result = await uploader.upload(input(path, { sensitivity: 'sensitive' }));

    expect(result).toEqual({ artifactId, bytes: Buffer.byteLength(content) });
    const mint = store.calls.find((call) => call.url.endsWith('/artifacts/upload-url'));
    expect(mint?.json).toMatchObject({ kind: 'trace', sensitivity: 'sensitive' });
    const sensitiveKey = deriveUploadUrlIdempotencyKey({
      runId: input(path).runId,
      producerId: input(path).producerId,
      executionKey: input(path).executionKey,
      attemptNo: 1,
      kind: 'trace',
      fileSha256: digest.sha256,
      mintNo: 0,
      sensitivity: 'sensitive',
    });
    const plainKey = deriveUploadUrlIdempotencyKey({
      runId: input(path).runId,
      producerId: input(path).producerId,
      executionKey: input(path).executionKey,
      attemptNo: 1,
      kind: 'trace',
      fileSha256: digest.sha256,
      mintNo: 0,
    });
    expect(mint?.headers.get('idempotency-key')).toBe(sensitiveKey);
    expect(sensitiveKey).not.toBe(plainKey);
    expect(store.calls.filter((call) => call.method === 'PUT')).toHaveLength(1);
  });

  it('refuses_without_a_put_when_the_server_omits_the_confirmation', async () => {
    const { path } = await attachment('trace.zip');
    const digest = await digestOfFile(path);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(digest.bytes));
      return json(201, uploadUrlBody(digest));
    });
    const uploader = serverUploader(store.fetch, [root], root);

    const error = await rejection(uploader.upload(input(path, { sensitivity: 'sensitive' })));

    expect(error.code).toBe('sensitivity_unconfirmed');
    expect(store.calls.filter((call) => call.method === 'PUT')).toEqual([]);
    expect(store.calls.some((call) => call.url.endsWith('/complete'))).toBe(false);
  });

  it('refuses_without_a_put_when_the_server_answers_normal', async () => {
    const { path } = await attachment('trace.zip');
    const digest = await digestOfFile(path);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(digest.bytes));
      return json(201, { ...uploadUrlBody(digest), sensitivity: 'normal' });
    });
    const uploader = serverUploader(store.fetch, [root], root);

    const error = await rejection(uploader.upload(input(path, { sensitivity: 'sensitive' })));

    expect(error.code).toBe('sensitivity_unconfirmed');
    expect(store.calls.filter((call) => call.method === 'PUT')).toEqual([]);
  });

  it('sends_no_sensitivity_member_for_an_ordinary_attachment', async () => {
    const { path } = await attachment('trace.zip');
    const digest = await digestOfFile(path);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(digest.bytes));
      return json(201, uploadUrlBody(digest));
    });
    const uploader = serverUploader(store.fetch, [root], root);

    const result = await uploader.upload(input(path));

    expect(result.artifactId).toBe(artifactId);
    const mint = store.calls.find((call) => call.url.endsWith('/artifacts/upload-url'));
    expect(mint?.json).not.toHaveProperty('sensitivity');
    expect(store.calls.filter((call) => call.method === 'PUT')).toHaveLength(1);
  });
});
