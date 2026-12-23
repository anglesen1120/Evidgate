import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { captureCliErrorAsync } from './commands/cliSpec.testing.js';
import { createDelegatedUploader, readDelegatedRequest } from './uploadDelegation.js';

import type { AttachmentUploadInput } from './attachmentUpload.js';
import type { DelegationChannel } from './uploadDelegation.js';

const protocol = 'evidgate.upload.v1';
const artifactId = '55555555-5555-4555-8555-555555555555';
const request = {
  protocol,
  id: 1,
  producerId: 'shard-1',
  executionKey: 'a'.repeat(64),
  attemptNo: 1,
  kind: 'trace',
  mediaType: 'application/zip',
  file: '/out/trace.zip',
  deadlineMs: 60_000,
};
const input: AttachmentUploadInput = {
  runId: '66666666-6666-4666-8666-666666666666',
  producerId: 'shard-1',
  executionKey: 'a'.repeat(64),
  attemptNo: 1,
  kind: 'trace',
  mediaType: 'application/zip',
  file: '/out/trace.zip',
};

describe('readDelegatedRequest', () => {
  it('ReadDelegatedRequest_WellFormedRequest_ReturnsItWithoutTheProtocolField', () => {
    const fields = Object.fromEntries(
      Object.entries(request).filter(([key]) => key !== 'protocol'),
    );

    expect(readDelegatedRequest(request)).toEqual(fields);
  });

  it('ReadDelegatedRequest_BoundaryValues_AreAccepted', () => {
    const edge = {
      ...request,
      attemptNo: 10_000,
      deadlineMs: 86_400_000,
      file: 'f'.repeat(4096),
      mediaType: 'm'.repeat(127),
    };

    expect(readDelegatedRequest(edge)).toBeDefined();
  });

  it.each([
    ['a missing protocol', { ...request, protocol: undefined }],
    ['another protocol version', { ...request, protocol: 'evidgate.upload.v2' }],
    ['a run id the child chose', { ...request, runId: '66666666-6666-4666-8666-666666666666' }],
    ['an unknown key', { ...request, extra: true }],
    ['an id of zero', { ...request, id: 0 }],
    ['a fractional id', { ...request, id: 1.5 }],
    ['an id that is text', { ...request, id: '1' }],
    ['an attempt of zero', { ...request, attemptNo: 0 }],
    ['an attempt above the bound', { ...request, attemptNo: 10_001 }],
    ['a zero deadline', { ...request, deadlineMs: 0 }],
    ['a deadline above one day', { ...request, deadlineMs: 86_400_001 }],
    ['an unknown kind', { ...request, kind: 'archive' }],
    ['an inherited property as kind', { ...request, kind: 'constructor' }],
    ['a short execution key', { ...request, executionKey: 'a'.repeat(63) }],
    ['an upper-case execution key', { ...request, executionKey: 'A'.repeat(64) }],
    ['an empty media type', { ...request, mediaType: '' }],
    ['a media type over 127 characters', { ...request, mediaType: 'm'.repeat(128) }],
    ['a media type with a control character', { ...request, mediaType: 'text/\nplain' }],
    ['an empty file', { ...request, file: '' }],
    ['a file over 4096 characters', { ...request, file: 'f'.repeat(4097) }],
    ['a file with a NUL', { ...request, file: '/out/a\0b' }],
    ['a file that is not text', { ...request, file: 7 }],
    ['a producer that is not text', { ...request, producerId: 1 }],
    ['an array', [request]],
    ['null', null],
    ['text', JSON.stringify(request)],
  ])('ReadDelegatedRequest_%s_IsRefused', (_what, message) => {
    expect(readDelegatedRequest(message)).toBeUndefined();
  });
});

class FakeChannel implements DelegationChannel {
  readonly sent: Array<Record<string, unknown>> = [];
  open = true;
  failSend = false;
  private listener: ((message: unknown) => void) | undefined;
  private closed: (() => void) | undefined;

  connected = (): boolean => this.open;

  send = (message: Record<string, unknown>, failed: () => void): void => {
    this.sent.push(message);
    if (this.failSend) failed();
  };

  listen = (onMessage: (message: unknown) => void, onClose: () => void): (() => void) => {
    this.listener = onMessage;
    this.closed = onClose;
    return () => {
      this.listener = undefined;
      this.closed = undefined;
    };
  };

  get listening(): boolean {
    return this.listener !== undefined;
  }

  reply(message: Record<string, unknown>): void {
    this.listener?.({ protocol, ...message });
  }

  close(): void {
    this.open = false;
    this.closed?.();
  }
}

describe('createDelegatedUploader', () => {
  let channel: FakeChannel;

  beforeEach(() => {
    vi.useFakeTimers();
    channel = new FakeChannel();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  /** Starts an upload and watches its refusal, so a later rejection is never unhandled. */
  function refusal(promise: Promise<unknown>): Promise<string> {
    return captureCliErrorAsync(() => promise).then((error) => error.code);
  }

  it('Upload_ParentAnswersOk_ResolvesWithTheArtifactAndSendsNoRunId', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const pending = uploader.upload(input);
    expect(channel.sent).toEqual([{ ...request, id: 1, deadlineMs: 30_000, protocol }]);
    channel.reply({ id: 1, ok: true, artifactId, bytes: 12 });

    await expect(pending).resolves.toEqual({ artifactId, bytes: 12 });
    expect(channel.listening).toBe(false);
  });

  it('Upload_ParentRefuses_RejectsWithTheCodeOnly', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const pending = refusal(uploader.upload(input));
    channel.reply({ id: 1, ok: false, code: 'capture_disabled' });

    expect(await pending).toBe('capture_disabled');
  });

  it('Upload_RepliesForOtherIdsOrMalformed_AreIgnoredUntilTheRightOneArrives', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);
    const pending = uploader.upload(input);
    let settled = false;
    void pending.then(() => (settled = true));

    channel.reply({ id: 2, ok: true, artifactId, bytes: 1 });
    channel.reply({ id: 1, ok: true, artifactId: 'not-a-uuid', bytes: 1 });
    channel.reply({ id: 1, ok: false, code: 'Bad Code With Spaces' });
    channel.reply({ id: 1, ok: true, artifactId, bytes: -1 });
    await Promise.resolve();
    expect(settled).toBe(false);

    channel.reply({ id: 1, ok: true, artifactId, bytes: 3 });
    await expect(pending).resolves.toEqual({ artifactId, bytes: 3 });
  });

  it('Upload_NoReplyBeforeTheDeadline_RejectsAbortedAndIgnoresALateReply', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const pending = refusal(uploader.upload(input, { deadlineMs: 50 }));
    await vi.advanceTimersByTimeAsync(49);
    expect(channel.sent[0]?.['deadlineMs']).toBe(50);
    await vi.advanceTimersByTimeAsync(1);

    expect(await pending).toBe('upload_aborted');
    expect(() => channel.reply({ id: 1, ok: true, artifactId, bytes: 1 })).not.toThrow();
    expect(channel.listening).toBe(false);
  });

  it('Upload_DeadlineOfOneUpload_LeavesTheOtherPending', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const short = refusal(uploader.upload(input, { deadlineMs: 10 }));
    const long = uploader.upload(input, { deadlineMs: 5_000 });
    await vi.advanceTimersByTimeAsync(10);
    expect(await short).toBe('upload_aborted');
    expect(channel.listening).toBe(true);
    channel.reply({ id: 2, ok: true, artifactId, bytes: 8 });

    await expect(long).resolves.toEqual({ artifactId, bytes: 8 });
  });

  it('Upload_DeadlineBelowOneMillisecond_IsRaisedToOne', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const pending = refusal(uploader.upload(input, { deadlineMs: 0.2 }));
    await vi.advanceTimersByTimeAsync(1);

    expect(await pending).toBe('upload_aborted');
    expect(channel.sent[0]?.['deadlineMs']).toBe(1);
  });

  it('Upload_CallerAborts_RejectsAbortedAndLaterRepliesDoNothing', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);
    const controller = new AbortController();

    const pending = refusal(uploader.upload(input, { signal: controller.signal }));
    controller.abort();

    expect(await pending).toBe('upload_aborted');
    expect(() => channel.reply({ id: 1, ok: true, artifactId, bytes: 1 })).not.toThrow();
  });

  it('Upload_AlreadyAborted_RejectsWithoutSending', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const code = await refusal(uploader.upload(input, { signal: AbortSignal.abort() }));

    expect(code).toBe('upload_aborted');
    expect(channel.sent).toEqual([]);
  });

  it('Upload_ChannelAlreadyDisconnected_RejectsWithoutSending', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);
    channel.open = false;

    expect(await refusal(uploader.upload(input))).toBe('upload_aborted');
    expect(channel.sent).toEqual([]);
  });

  it('Upload_SendFails_RejectsAborted', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);
    channel.failSend = true;

    expect(await refusal(uploader.upload(input))).toBe('upload_aborted');
  });

  it('Upload_ChannelCloses_RejectsEveryPendingUploadAndDetaches', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);

    const all = [1, 2, 3].map(() => refusal(uploader.upload(input)));
    channel.close();

    expect(await Promise.all(all)).toEqual(['upload_aborted', 'upload_aborted', 'upload_aborted']);
    expect(channel.listening).toBe(false);
  });

  it('Upload_EachUploadGetsItsOwnIdAndMatchesItsOwnReply', async () => {
    const uploader = createDelegatedUploader(channel, 30_000);
    const other = '77777777-7777-4777-8777-777777777777';

    const first = uploader.upload(input);
    const second = uploader.upload(input);
    channel.reply({ id: 2, ok: true, artifactId: other, bytes: 2 });
    channel.reply({ id: 1, ok: true, artifactId, bytes: 1 });

    expect(channel.sent.map((message) => message['id'])).toEqual([1, 2]);
    await expect(first).resolves.toEqual({ artifactId, bytes: 1 });
    await expect(second).resolves.toEqual({ artifactId: other, bytes: 2 });
  });
});
