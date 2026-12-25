// The spool delegation the reporter uses without a credential: one request file per attachment,
// parsed back by the agent, and refused for anything that is not exactly one well-formed request.
import { mkdtemp, readFile, readdir, rm, stat, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import {
  attachmentRequestsDirectory,
  createSpoolRequestUploader,
  maxAttachmentRequestBytes,
  readAttachmentRequest,
} from './attachmentRequests.js';
import { CliError } from './errors.js';

const runId = '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8';
const producerId = 'shard-2';
const executionKey = 'b7'.repeat(32);
const placeholderPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

let root = '';

beforeEach(async () => {
  root = await mkdtemp(join(tmpdir(), 'evidgate-attachment-requests-'));
});

afterEach(async () => {
  await rm(root, { recursive: true, force: true });
});

describe('createSpoolRequestUploader', () => {
  it('writes_one_request_per_attachment_that_readAttachmentRequest_reads_back', async () => {
    const file = join(root, 'trace.zip');
    const content = 'trace-bytes';
    await writeFile(file, content);
    const uploader = createSpoolRequestUploader(root);

    const first = await uploader.upload({
      runId,
      producerId,
      executionKey,
      attemptNo: 2,
      kind: 'trace',
      mediaType: 'application/zip',
      file,
    });
    const second = await uploader.upload({
      runId,
      producerId,
      executionKey,
      attemptNo: 2,
      kind: 'trace',
      mediaType: 'application/zip',
      file,
    });

    expect(first.artifactId).toMatch(placeholderPattern);
    expect(first.bytes).toBe(Buffer.byteLength(content));
    expect(second.artifactId).toMatch(placeholderPattern);
    expect(second.artifactId).not.toBe(first.artifactId);

    const directory = join(root, attachmentRequestsDirectory);
    expect((await readdir(directory)).sort()).toEqual(
      [`${first.artifactId}.json`, `${second.artifactId}.json`].sort(),
    );
    const path = join(directory, `${first.artifactId}.json`);
    const text = await readFile(path, 'utf8');
    expect(text.length).toBeLessThanOrEqual(maxAttachmentRequestBytes);
    expect(readAttachmentRequest(text)).toEqual({
      placeholderId: first.artifactId,
      runId,
      producerId,
      executionKey,
      attemptNo: 2,
      kind: 'trace',
      mediaType: 'application/zip',
      file,
    });
    expect((await stat(path)).mode & 0o777).toBe(0o600);
  });

  it('refuses_to_queue_an_attachment_after_the_caller_aborted', async () => {
    const uploader = createSpoolRequestUploader(root);
    const controller = new AbortController();
    controller.abort();

    const refused = await uploader
      .upload(
        {
          runId,
          producerId,
          executionKey,
          attemptNo: 1,
          kind: 'trace',
          mediaType: 'application/zip',
          file: join(root, 'trace.zip'),
        },
        { signal: controller.signal },
      )
      .catch((error: unknown) => error);

    expect(refused).toBeInstanceOf(CliError);
    expect((refused as CliError).code).toBe('upload_aborted');
    await expect(readdir(root)).resolves.toEqual([]);
  });

  it('pre_screens_no_kind_at_the_spool_stage', () => {
    const uploader = createSpoolRequestUploader(root);

    expect(Object.values(uploader.kindMaxBytes)).not.toContain(0);
    expect(Object.values(uploader.kindMaxBytes).every((cap) => cap === undefined)).toBe(true);
  });
});

describe('readAttachmentRequest', () => {
  const valid = {
    protocol: 'evidgate.attachment-request.v1',
    placeholderId: '11111111-1111-4111-8111-111111111111',
    runId,
    producerId,
    executionKey,
    attemptNo: 1,
    kind: 'screenshot',
    mediaType: 'image/png',
    file: '/workspace/checkout/test-results/shot.png',
  };

  it('returns_undefined_for_any_malformed_request', () => {
    const cases: readonly [string, unknown][] = [
      ['invalid json', '{not json'],
      ['an array', [valid]],
      ['a wrong protocol', { ...valid, protocol: 'evidgate.attachment-request.v2' }],
      ['an unknown member', { ...valid, extra: 'x' }],
      ['a missing placeholder', { ...valid, placeholderId: undefined }],
      ['a non-uuid placeholder', { ...valid, placeholderId: 'placeholder' }],
      ['a non-string run', { ...valid, runId: 7 }],
      ['a zero attempt', { ...valid, attemptNo: 0 }],
      ['an unknown kind', { ...valid, kind: 'unknown_kind' }],
      ['a media type with control characters', { ...valid, mediaType: 'image/\n' }],
      ['a NUL in the file', { ...valid, file: '/workspace/checkout/a\0b' }],
      ['a bad execution key', { ...valid, executionKey: 'abc' }],
      ['a missing file', { ...valid, file: undefined }],
    ];

    for (const [label, value] of cases) {
      const text = typeof value === 'string' ? value : JSON.stringify(value);
      expect(readAttachmentRequest(text), label).toBeUndefined();
    }
    expect(readAttachmentRequest(JSON.stringify(valid))).toEqual({
      placeholderId: valid.placeholderId,
      runId: valid.runId,
      producerId: valid.producerId,
      executionKey: valid.executionKey,
      attemptNo: valid.attemptNo,
      kind: valid.kind,
      mediaType: valid.mediaType,
      file: valid.file,
    });
  });
});
