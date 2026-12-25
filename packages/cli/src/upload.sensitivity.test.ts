// The raise-only sensitivity of `uploadFile()`: the body carries it, the idempotency key changes
// with it, and no byte is sent unless the server's upload-url answer confirms it.
import { readFile } from 'node:fs/promises';

import { describe, expect, it } from 'vitest';

import { deriveUploadUrlIdempotencyKey, uploadFile } from './upload.js';
import {
  artifactId,
  executionKey,
  harness,
  json,
  producerId,
  readyBody,
  runId,
  uploadUrlBody,
  uploadUrlCall,
  useUploadSpec,
} from './upload.testing.js';

describe('uploadFile sensitivity', () => {
  const { file, request } = useUploadSpec();

  it('sends_the_sensitivity_member_and_a_different_idempotency_key', async () => {
    const { opened, sha256 } = await file('trace.zip');
    const bytes = await readFile(opened.realPath);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(bytes.byteLength));
      return json(201, { ...uploadUrlBody({ bytes, sha256 }), sensitivity: 'sensitive' });
    });

    const outcome = await uploadFile(
      request({ opened, sha256 }, store, undefined, { sensitivity: 'sensitive' }),
    );

    expect(outcome).toMatchObject({ artifactId, state: 'ready', bytes: bytes.byteLength });
    const call = uploadUrlCall(store.calls);
    expect(call.json).toMatchObject({
      run_id: runId,
      producer_id: producerId,
      execution_key: executionKey,
      attempt_no: 1,
      kind: 'trace',
      sensitivity: 'sensitive',
    });
    const sensitiveKey = deriveUploadUrlIdempotencyKey({
      runId,
      producerId,
      executionKey,
      attemptNo: 1,
      kind: 'trace',
      fileSha256: sha256,
      mintNo: 0,
      sensitivity: 'sensitive',
    });
    const plainKey = deriveUploadUrlIdempotencyKey({
      runId,
      producerId,
      executionKey,
      attemptNo: 1,
      kind: 'trace',
      fileSha256: sha256,
      mintNo: 0,
    });
    expect(call.headers.get('idempotency-key')).toBe(sensitiveKey);
    expect(sensitiveKey).not.toBe(plainKey);
    expect(store.calls.filter((entry) => entry.method === 'PUT')).toHaveLength(1);
  });

  it('sends_no_byte_when_the_server_answer_omits_the_confirmation', async () => {
    const { opened, sha256 } = await file('trace.zip');
    const bytes = await readFile(opened.realPath);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(bytes.byteLength));
      return json(201, uploadUrlBody({ bytes, sha256 }));
    });

    await expect(
      uploadFile(request({ opened, sha256 }, store, undefined, { sensitivity: 'sensitive' })),
    ).rejects.toMatchObject({ code: 'sensitivity_unconfirmed' });

    expect(store.calls.filter((entry) => entry.method === 'PUT')).toEqual([]);
    expect(store.calls.some((entry) => entry.url.endsWith('/complete'))).toBe(false);
  });

  it('sends_no_byte_when_the_server_answers_a_normal_sensitivity', async () => {
    const { opened, sha256 } = await file('trace.zip');
    const bytes = await readFile(opened.realPath);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(bytes.byteLength));
      return json(201, { ...uploadUrlBody({ bytes, sha256 }), sensitivity: 'normal' });
    });

    await expect(
      uploadFile(request({ opened, sha256 }, store, undefined, { sensitivity: 'sensitive' })),
    ).rejects.toMatchObject({ code: 'sensitivity_unconfirmed' });

    expect(store.calls.filter((entry) => entry.method === 'PUT')).toEqual([]);
  });

  it('sends_no_sensitivity_member_and_puts_for_an_ordinary_attachment', async () => {
    const { opened, sha256 } = await file('trace.zip');
    const bytes = await readFile(opened.realPath);
    const store = harness((call) => {
      if (call.method === 'PUT') return new Response(null, { status: 200 });
      if (call.url.endsWith('/complete')) return json(200, readyBody(bytes.byteLength));
      return json(201, uploadUrlBody({ bytes, sha256 }));
    });

    const outcome = await uploadFile(request({ opened, sha256 }, store, undefined));

    expect(outcome).toMatchObject({ artifactId, state: 'ready' });
    const call = uploadUrlCall(store.calls);
    expect(call.json).not.toHaveProperty('sensitivity');
    expect(call.headers.get('idempotency-key')).toBe(
      deriveUploadUrlIdempotencyKey({
        runId,
        producerId,
        executionKey,
        attemptNo: 1,
        kind: 'trace',
        fileSha256: sha256,
        mintNo: 0,
      }),
    );
    expect(store.calls.filter((entry) => entry.method === 'PUT')).toHaveLength(1);
  });
});
