import { TestBed } from '@angular/core/testing';

import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import type { PresignedUploadOutcome } from '../../../core/http/presigned-upload';
import {
  ARTIFACT,
  attachmentStub,
  COMPLETED,
  DOCX,
  POLICY,
  synthetic,
  UPLOAD_URL,
  view,
} from './generation-attachment.testing';
import {
  GenerationAttachmentStore,
  SCAN_POLL_MAX,
  SCAN_POLL_MS,
} from './generation-attachment.store';
import { GenerationFlowStore } from './generation-flow.store';
import { apiFailure } from './generation-stages.testing';
import { deferred } from './generation.testing';

describe('GenerationAttachmentStore', () => {
  let data: ReturnType<typeof attachmentStub>;
  const createIntake = vi.fn<AuthoringGenerationDataService['createIntake']>();
  let store: InstanceType<typeof GenerationAttachmentStore>;
  let flow: InstanceType<typeof GenerationFlowStore>;

  beforeEach(() => {
    data = attachmentStub();
    createIntake.mockReset();
    createIntake.mockResolvedValue({
      intake_id: 'i1',
      state: 'ready',
      caps: {} as never,
      version: 1,
    });
    TestBed.configureTestingModule({
      providers: [
        GenerationFlowStore,
        GenerationAttachmentStore,
        { provide: AuthoringAttachmentDataService, useValue: data },
        { provide: AuthoringGenerationDataService, useValue: { createIntake } },
      ],
    });
    flow = TestBed.inject(GenerationFlowStore);
    store = TestBed.inject(GenerationAttachmentStore);
    flow.configure({ projectId: 'project-1', locale: 'en', canGenerate: true, narrow: false });
    store.configure('project-1');
  });
  afterEach(() => vi.useRealTimers());

  const settled = (): Promise<void> => vi.waitFor(() => expect(store.busy()).toBe(false));

  it('uploads, completes and waits for a clean scan before the document joins the input', async () => {
    const answer = deferred<PresignedUploadOutcome>();
    data.send.mockReturnValue(answer.promise);
    store.choose(synthetic('a.docx', DOCX), POLICY);
    await vi.waitFor(() => expect(store.phase()).toBe('uploading'));
    expect(flow.attachmentPending()).toBe(true);
    expect(data.requestUpload.mock.calls[0]?.[1]).toEqual({
      kind: 'requirement_document',
      media_type: DOCX,
      bytes: 4,
      sha256: expect.stringMatching(/^sha256:[0-9a-f]{64}$/) as unknown,
      file_name: 'a.docx',
    });
    const sent = data.send.mock.calls[0]![0];
    expect([sent.url, sent.headers]).toEqual([UPLOAD_URL.upload_url, UPLOAD_URL.required_headers]);
    sent.onProgress(2);
    expect(store.sentBytes()).toBe(2);

    data.read.mockResolvedValueOnce(view({ state: 'uploaded', scan_state: 'pending' }));
    vi.useFakeTimers();
    answer.resolve({ kind: 'sent' });
    await vi.waitFor(() => expect(store.phase()).toBe('scanning'));
    expect(data.complete.mock.calls[0]?.[1]).toBe(ARTIFACT);
    expect(flow.document()).toBeNull();
    await vi.advanceTimersByTimeAsync(SCAN_POLL_MS);
    expect(data.read.mock.calls.length).toBeGreaterThan(1);
    expect(store.phase()).toBe('ready');
    expect(flow.attachmentPending()).toBe(false);
    expect(flow.document()).toEqual({ artifactId: ARTIFACT, kind: 'docx' });
    // The signed URL is a credential: it is never kept.
    expect(JSON.stringify([store.file(), store.artifactId(), store.problem()])).not.toContain(
      'signature',
    );
    // A document gets its intake when analysed, not here.
    expect(createIntake).not.toHaveBeenCalled();
  });

  it('refuses a file by the policy before any request', () => {
    store.choose(synthetic('a.pdf', 'application/pdf', 1025), POLICY);
    expect(store.problem()).toMatchObject({ reason: 'oversized', capBytes: 1024 });
    store.choose(synthetic('a.txt', 'text/plain'), POLICY);
    expect(store.problem()?.reason).toBe('unsupported_type');
    store.choose(synthetic('a.png', 'image/png', 0), POLICY);
    expect(store.problem()?.reason).toBe('empty_file');
    expect(data.requestUpload).not.toHaveBeenCalled();
    expect(flow.attachmentPending()).toBe(false);
  });

  it.each([
    [{ kind: 'blocked' }, 'storage_blocked', null],
    [{ kind: 'stalled' }, 'storage_stalled', null],
    [{ kind: 'refused', status: 403 }, 'storage_refused', 'HTTP 403'],
  ] as const)('ends the transfer %o as a retryable failure', async (outcome, reason, code) => {
    data.send.mockResolvedValueOnce(outcome);
    store.choose(synthetic(), POLICY);
    await settled();
    expect(store.problem()).toMatchObject({ reason, code });
    expect(data.complete).not.toHaveBeenCalled();
    expect(flow.attachmentPending()).toBe(false);

    store.retry();
    await settled();
    expect(store.phase()).toBe('ready');
    expect(data.requestUpload).toHaveBeenCalledTimes(2);
  });

  it('shows the server refusals of the upload URL: quota, scope, rejected file', async () => {
    data.requestUpload.mockRejectedValueOnce(
      apiFailure({ kind: 'rate_limited', status: 429, code: 'quota_exceeded' }),
    );
    store.choose(synthetic(), POLICY);
    await settled();
    expect(store.problem()?.reason).toBe('quota');
    store.retry();
    expect(data.requestUpload).toHaveBeenCalledTimes(1);

    data.requestUpload.mockRejectedValueOnce(
      apiFailure({
        kind: 'forbidden',
        status: 403,
        code: 'project_scope_mismatch',
        retryable: false,
      }),
    );
    store.choose(synthetic(), POLICY);
    await settled();
    expect(store.problem()).toMatchObject({ reason: 'denied', code: 'project_scope_mismatch' });

    data.complete.mockResolvedValueOnce({
      ...COMPLETED,
      state: 'rejected',
      failure_code: 'secret_rejected',
    });
    store.choose(synthetic(), POLICY);
    await settled();
    expect(store.problem()).toMatchObject({ reason: 'rejected', code: 'secret_rejected' });
    expect(data.read).not.toHaveBeenCalled();
  });

  it('retries a failed completion with the same key and without sending the bytes again', async () => {
    data.complete.mockRejectedValueOnce(apiFailure());
    store.choose(synthetic(), POLICY);
    await settled();
    expect(store.problem()?.reason).toBe('api_failed');
    store.retry();
    await settled();
    expect(store.phase()).toBe('ready');
    expect(data.send).toHaveBeenCalledTimes(1);
    expect(data.complete.mock.calls[1]?.[2]).toBe(data.complete.mock.calls[0]?.[2]);
  });

  it('rejects a flagged scan and reports a scan that never finishes, then keeps blocking', async () => {
    data.read.mockResolvedValueOnce(view({ scan_state: 'flagged' }));
    store.choose(synthetic(), POLICY);
    await settled();
    expect(store.problem()?.reason).toBe('rejected');
    expect(flow.document()).toBeNull();

    vi.useFakeTimers();
    data.read.mockResolvedValue(view({ state: 'uploaded', scan_state: 'pending' }));
    store.choose(synthetic(), POLICY);
    await vi.waitFor(() => expect(store.phase()).toBe('scanning'));
    expect(flow.attachmentPending()).toBe(true);
    await vi.advanceTimersByTimeAsync(SCAN_POLL_MAX * 2_000);
    expect(store.problem()?.reason).toBe('scan_delayed');
    expect(data.read).toHaveBeenCalledTimes(1 + SCAN_POLL_MAX);
    expect(flow.attachmentPending()).toBe(true);
  });

  it('records a clean image as a reference intake and keeps the typed text as the source', async () => {
    createIntake.mockRejectedValueOnce(apiFailure());
    store.choose(synthetic('a.png', 'image/png'), POLICY);
    await vi.waitFor(() => expect(store.reference()).toBe('failed'));
    expect(flow.document()).toBeNull();
    store.retryReference();
    await vi.waitFor(() => expect(store.reference()).toBe('recorded'));
    expect(createIntake.mock.calls[1]?.[1]).toEqual({ kind: 'image', artifact_id: ARTIFACT });
    expect(createIntake.mock.calls[1]?.[2]).toBe(createIntake.mock.calls[0]?.[2]);
  });

  it('cancels a running transfer, stops it and empties the attachment', async () => {
    const answer = deferred<PresignedUploadOutcome>();
    data.send.mockImplementation((request) => {
      request.signal.addEventListener('abort', () => answer.resolve({ kind: 'aborted' }));
      return answer.promise;
    });
    store.choose(synthetic(), POLICY);
    await vi.waitFor(() => expect(store.phase()).toBe('uploading'));
    store.cancel();
    expect(store.phase()).toBe('cancelling');
    await vi.waitFor(() => expect(store.phase()).toBe('empty'));
    expect(data.complete).not.toHaveBeenCalled();
    expect(flow.attachmentPending()).toBe(false);
  });

  it('stops polling when the project changes and drops the old attachment', async () => {
    vi.useFakeTimers();
    data.read.mockResolvedValue(view({ scan_state: 'pending', state: 'uploaded' }));
    store.choose(synthetic(), POLICY);
    await vi.waitFor(() => expect(data.read).toHaveBeenCalledTimes(1));
    store.configure('project-2');
    await vi.advanceTimersByTimeAsync(10_000);
    expect(data.read).toHaveBeenCalledTimes(1);
    expect(store.phase()).toBe('empty');
  });
});
