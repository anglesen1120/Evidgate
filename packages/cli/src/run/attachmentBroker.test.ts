import { describe, expect, it, vi } from 'vitest';

import { deferred } from '../deferred.js';
import { CliError } from '../errors.js';
import { artifactKindMaxBytes } from '../uploadPaths.js';
import { createUploadBroker, maxDelegatedUploads } from './attachmentBroker.js';

import type { Deferred } from '../deferred.js';
import type {
  AttachmentUploadContext,
  AttachmentUploader,
  AttachmentUploadInput,
  AttachmentUploadResult,
} from '../attachmentUpload.js';

const runId = '88888888-8888-4888-8888-888888888888';
const artifactId = '99999999-9999-4999-8999-999999999999';
const producerId = 'shard-1';

function message(id: number, overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    protocol: 'evidgate.upload.v1',
    id,
    producerId,
    executionKey: 'c'.repeat(64),
    attemptNo: 1,
    kind: 'trace',
    mediaType: 'application/zip',
    file: '/out/trace.zip',
    deadlineMs: 60_000,
    ...overrides,
  };
}

interface Call {
  readonly input: AttachmentUploadInput;
  readonly ctx: AttachmentUploadContext | undefined;
}

/** An uploader that answers at once, or holds every upload until the test releases it. */
class FakeUploader implements AttachmentUploader {
  readonly kindMaxBytes = artifactKindMaxBytes;
  readonly calls: Call[] = [];
  readonly held: Array<Deferred<AttachmentUploadResult>> = [];
  maxInFlight = 0;
  private inFlight = 0;

  constructor(
    private readonly hold = false,
    private readonly fail?: Error,
  ) {}

  async upload(
    input: AttachmentUploadInput,
    ctx?: AttachmentUploadContext,
  ): Promise<AttachmentUploadResult> {
    this.calls.push({ input, ctx });
    this.inFlight += 1;
    this.maxInFlight = Math.max(this.maxInFlight, this.inFlight);
    try {
      if (this.fail !== undefined) throw this.fail;
      if (!this.hold) return { artifactId, bytes: 5 };
      const gate = deferred<AttachmentUploadResult>();
      ctx?.signal?.addEventListener('abort', () => {
        gate.reject(new CliError('aborted', { code: 'upload_aborted' }));
      });
      this.held.push(gate);
      return await gate.promise;
    } finally {
      this.inFlight -= 1;
    }
  }
}

function setup(uploader: FakeUploader, disabled: readonly string[] = []) {
  const replies: Array<Record<string, unknown>> = [];
  const broker = createUploadBroker({
    uploader,
    runId,
    producerId,
    disabledKinds: new Set(disabled),
  });
  const send = (raw: unknown): void => broker.handle(raw, (answer) => replies.push(answer));
  return { broker, send, replies };
}

describe('createUploadBroker', () => {
  it('Handle_RequestOfTheProducer_UploadsUnderTheBrokersRunAndAnswersTheArtifact', async () => {
    const uploader = new FakeUploader();
    const { broker, send, replies } = setup(uploader);

    send(message(7));
    await broker.close(false);

    expect(uploader.calls).toHaveLength(1);
    expect(uploader.calls[0]?.input).toMatchObject({
      runId,
      producerId,
      kind: 'trace',
      attemptNo: 1,
    });
    expect(uploader.calls[0]?.ctx?.deadlineMs).toBe(60_000);
    expect(replies).toEqual([
      { protocol: 'evidgate.upload.v1', id: 7, ok: true, artifactId, bytes: 5 },
    ]);
  });

  it('Handle_RequestNamingAnotherProducer_IsRefusedWithoutUpload', async () => {
    const uploader = new FakeUploader();
    const { broker, send, replies } = setup(uploader);

    send(message(1, { producerId: 'shard-2' }));
    send(message(2));
    await broker.close(false);

    expect(replies).toMatchObject([
      { id: 1, ok: false, code: 'upload_refused' },
      { id: 2, ok: true },
    ]);
    expect(uploader.calls.map((call) => call.input.producerId)).toEqual([producerId]);
  });

  it('Handle_RequestCarryingARunId_IsDroppedWithoutUploadOrReply', async () => {
    const uploader = new FakeUploader();
    const { broker, send, replies } = setup(uploader);

    send(message(1, { runId: '00000000-0000-4000-8000-000000000000' }));
    await broker.close(false);

    expect(uploader.calls).toEqual([]);
    expect(replies).toEqual([]);
  });

  it.each([null, 'upload', 42, { protocol: 'other' }, message(1, { kind: 'bogus' })])(
    'Handle_MessageThatIsNotARequest_%j_GetsNoReplyAndNoUpload',
    async (raw) => {
      const uploader = new FakeUploader();
      const { broker, send, replies } = setup(uploader);

      send(raw);
      await broker.close(false);

      expect(uploader.calls).toEqual([]);
      expect(replies).toEqual([]);
    },
  );

  it('Handle_DisabledKind_IsRefusedWithoutUploadWhileOtherKindsUpload', async () => {
    const uploader = new FakeUploader();
    const { broker, send, replies } = setup(uploader, ['video']);

    send(message(1, { kind: 'video' }));
    send(message(2, { kind: 'screenshot' }));
    await broker.close(false);

    expect(replies).toMatchObject([
      { id: 1, ok: false, code: 'capture_disabled' },
      { id: 2, ok: true },
    ]);
    expect(uploader.calls.map((call) => call.input.kind)).toEqual(['screenshot']);
  });

  it('Handle_UploaderRefusesWithACliError_AnswersItsCodeButNeverItsText', async () => {
    const quoted = 'https://objects.example.test/put?signature=abc123';
    const uploader = new FakeUploader(
      false,
      new CliError(`refused ${quoted} for /out/trace.zip`, {
        code: 'upload_too_large',
        hint: `see ${quoted}`,
      }),
    );
    const { broker, send, replies } = setup(uploader);

    send(message(1));
    await broker.close(false);

    expect(replies).toEqual([
      { protocol: 'evidgate.upload.v1', id: 1, ok: false, code: 'upload_too_large' },
    ]);
    expect(JSON.stringify(replies)).not.toMatch(/https|signature|trace\.zip|refused/);
  });

  it('Handle_UploaderThrowsAnythingElse_AnswersUploadFailedWithoutItsMessage', async () => {
    const uploader = new FakeUploader(
      false,
      new Error('Bearer abc.def https://host/path?token=zzz'),
    );
    const { broker, send, replies } = setup(uploader);

    send(message(1));
    await broker.close(false);

    expect(replies).toEqual([
      { protocol: 'evidgate.upload.v1', id: 1, ok: false, code: 'upload_failed' },
    ]);
  });

  it('Handle_ManyRequestsAtOnce_NeverRunsMoreThanFourUploadsAndRunsThemAll', async () => {
    const uploader = new FakeUploader(true);
    const { broker, send, replies } = setup(uploader);

    for (let id = 1; id <= 10; id += 1) send(message(id));
    expect(uploader.calls).toHaveLength(4);

    for (let released = 0; released < 10; released += 1) {
      await vi.waitFor(() => expect(uploader.held.length).toBeGreaterThan(released));
      uploader.held[released]?.resolve({ artifactId, bytes: 1 });
    }
    await broker.close(false);

    expect(uploader.maxInFlight).toBe(4);
    expect(uploader.calls).toHaveLength(10);
    expect(replies.filter((reply) => reply['ok'] === true)).toHaveLength(10);
  });

  it('Handle_RequestsBeyondTheTotalBound_AreRefusedWithoutUpload', async () => {
    const uploader = new FakeUploader();
    const { broker, send, replies } = setup(uploader);

    for (let id = 1; id <= maxDelegatedUploads; id += 1) send(message(id));
    send(message(maxDelegatedUploads + 1));
    await broker.close(false);

    expect(uploader.calls).toHaveLength(maxDelegatedUploads);
    const over = replies.find((reply) => reply['id'] === maxDelegatedUploads + 1);
    expect(over).toMatchObject({ ok: false, code: 'attachment_limit' });
    expect(replies.filter((reply) => reply['ok'] === true)).toHaveLength(maxDelegatedUploads);
  });

  it('Handle_ProducerRefusedRequests_CountAgainstTheTotalBound', async () => {
    const uploader = new FakeUploader();
    const { broker, send } = setup(uploader);

    for (let id = 1; id <= 3; id += 1) send(message(id, { producerId: 'shard-9' }));
    for (let id = 4; id <= 3 + maxDelegatedUploads; id += 1) send(message(id));
    await broker.close(false);

    // The bound is on what the child asks for, so a refused ask spends it too.
    expect(uploader.calls.length).toBe(maxDelegatedUploads - 3);
  });

  it('Close_NotAbandoned_WaitsForRunningAndQueuedUploads', async () => {
    const uploader = new FakeUploader(true);
    const { broker, send, replies } = setup(uploader);
    for (let id = 1; id <= 6; id += 1) send(message(id));

    let closed = false;
    const closing = broker.close(false).then(() => (closed = true));
    await Promise.resolve();
    expect(closed).toBe(false);
    for (let released = 0; released < 6; released += 1) {
      await vi.waitFor(() => expect(uploader.held.length).toBeGreaterThan(released));
      uploader.held[released]?.resolve({ artifactId, bytes: 1 });
    }
    await closing;

    expect(replies).toHaveLength(6);
    expect(uploader.calls.every((call) => call.ctx?.signal?.aborted === false)).toBe(true);
  });

  it('Close_Abandoned_AbortsRunningUploadsAndDropsQueuedOnes', async () => {
    const uploader = new FakeUploader(true);
    const { broker, send, replies } = setup(uploader);
    for (let id = 1; id <= 6; id += 1) send(message(id));

    await broker.close(true);

    expect(uploader.calls).toHaveLength(4);
    expect(uploader.calls.every((call) => call.ctx?.signal?.aborted === true)).toBe(true);
    expect(replies).toMatchObject(
      [1, 2, 3, 4].map((id) => ({ id, ok: false, code: 'upload_aborted' })),
    );
  });

  it('Close_NothingPending_ResolvesAtOnce', async () => {
    const { broker } = setup(new FakeUploader());

    await expect(broker.close(true)).resolves.toBeUndefined();
  });
});
