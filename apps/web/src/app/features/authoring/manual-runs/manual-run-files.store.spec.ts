import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { ManualRunFilesStore } from './manual-run-files.store';
import type { ManualRunFilesHandlers } from './manual-run-files.model';
import { fileProblemText } from './manual-run.copy';

function file(name: string, type: string, bytes = 3): File {
  return new File([new Uint8Array(bytes).fill(1)], name, { type });
}

describe('ManualRunFilesStore', () => {
  let store: ReturnType<typeof createStore>;
  let data: {
    requestUpload: ReturnType<typeof vi.fn>;
    send: ReturnType<typeof vi.fn>;
    complete: ReturnType<typeof vi.fn>;
    getArtifactDownloadUrl: ReturnType<typeof vi.fn>;
  };
  let handlers: ManualRunFilesHandlers;

  function createStore() {
    data = {
      requestUpload: vi.fn(),
      send: vi.fn(),
      complete: vi.fn(),
      getArtifactDownloadUrl: vi.fn(),
    };
    handlers = {
      onClosed: vi.fn(),
      onAccessLost: vi.fn(),
      onSettled: vi.fn(),
      onDownloadStarted: vi.fn(),
    };
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ManualRunFilesStore,
        { provide: ManualRunsDataService, useValue: data },
      ],
    });
    const instance = TestBed.inject(ManualRunFilesStore);
    instance.bind('r1', handlers);
    return instance;
  }

  beforeEach(() => {
    store = createStore();
  });
  afterEach(() => TestBed.resetTestingModule());

  it('refuses locally disallowed and empty files without any request', () => {
    store.add('rc1', [file('notes.txt', 'text/plain'), file('empty.png', 'image/png', 0)]);
    expect(store.files('rc1').map((item) => [item.phase, item.problem?.reason])).toEqual([
      ['refused', 'type_not_allowed'],
      ['refused', 'empty'],
    ]);
    expect(data.requestUpload).not.toHaveBeenCalled();
    expect(data.send).not.toHaveBeenCalled();
  });

  it('refuses an 11th file before any request and keeps the first ten', () => {
    const ten = Array.from({ length: 10 }, (_, index) => file(`note-${index}.txt`, 'text/plain'));
    store.add('rc1', ten);
    expect(store.files('rc1')).toHaveLength(10);

    store.add('rc1', [file('eleventh.png', 'image/png')]);
    expect(store.files('rc1')).toHaveLength(10);
    expect(store.limitNotice()).toEqual({ runCaseId: 'rc1', max: 10 });
    expect(data.requestUpload).not.toHaveBeenCalled();
    expect(store.files('rc1').some((item) => item.name === 'eleventh.png')).toBe(false);
  });

  it('marks a file expired when the signed upload link has already passed', async () => {
    data.requestUpload.mockResolvedValue({
      artifact_id: 'a1',
      object_key: 'k1',
      upload_url: 'https://uploads.example/put',
      required_headers: {},
      expires_at: '2000-01-01T00:00:00Z',
    });
    store.add('rc1', [file('shot.png', 'image/png')]);
    await vi.waitFor(() => {
      expect(store.files('rc1')[0]?.phase).not.toBe('selecting');
    });
    const item = store.files('rc1')[0];
    expect(item?.phase).toBe('expired');
    expect(item?.problem?.reason).toBe('expired');
    expect(data.send).not.toHaveBeenCalled();
    expect(handlers.onSettled).toHaveBeenCalledWith(expect.objectContaining({ phase: 'expired' }));
  });

  it('marks a file refused when complete answers rejected with a failure code', async () => {
    data.requestUpload.mockResolvedValue({
      artifact_id: 'a1',
      object_key: 'k1',
      upload_url: 'https://uploads.example/put',
      required_headers: {},
      expires_at: '2999-01-01T00:00:00Z',
    });
    data.send.mockResolvedValue({ kind: 'sent' });
    data.complete.mockResolvedValue({
      artifact_id: 'a1',
      state: 'rejected',
      bytes: 3,
      scan_state: null,
      failure_code: 'size_mismatch',
    });
    store.add('rc1', [file('shot.png', 'image/png')]);
    await vi.waitFor(() => expect(store.files('rc1')[0]?.phase).toBe('refused'));
    const item = store.files('rc1')[0];
    expect(item?.phase).toBe('refused');
    expect(item?.problem).toEqual(
      expect.objectContaining({ reason: 'rejected', code: 'size_mismatch' }),
    );
    expect(store.readyIds('rc1')).toEqual([]);
  });

  it('marks ready only after complete answers ready and reports ready ids', async () => {
    data.requestUpload.mockResolvedValue({
      artifact_id: 'a1',
      object_key: 'k1',
      upload_url: 'https://uploads.example/put',
      required_headers: {},
      expires_at: '2999-01-01T00:00:00Z',
    });
    data.send.mockResolvedValue({ kind: 'sent' });
    data.complete.mockResolvedValue({
      artifact_id: 'a1',
      state: 'ready',
      bytes: 3,
      scan_state: 'pending',
      failure_code: null,
    });
    store.add('rc1', [file('shot.png', 'image/png')]);
    await vi.waitFor(() => expect(store.files('rc1')[0]?.phase).toBe('ready'));
    const item = store.files('rc1')[0];
    expect(item?.phase).toBe('ready');
    expect(item?.scanPending).toBe(true);
    expect(store.readyIds('rc1')).toEqual(['a1']);
    expect(store.blocking('rc1')).toBe(0);
    expect(handlers.onSettled).toHaveBeenCalledWith(expect.objectContaining({ phase: 'ready' }));
  });

  it('moves an unreadable file to failed with words and a retry, and sends nothing', async () => {
    const unreadable = file('shot.png', 'image/png');
    vi.spyOn(unreadable, 'arrayBuffer').mockRejectedValue(
      new DOMException('gone', 'NotReadableError'),
    );
    store.add('rc1', [unreadable]);
    await vi.waitFor(() => expect(store.files('rc1')[0]?.phase).toBe('failed'));
    const item = store.files('rc1')[0];
    expect(item?.phase).toBe('failed');
    expect(item?.problem?.reason).toBe('unreadable');
    expect(data.requestUpload).not.toHaveBeenCalled();
    expect(handlers.onSettled).toHaveBeenCalledWith(expect.objectContaining({ phase: 'failed' }));
    expect(fileProblemText('unreadable')).toContain('could not be read');
  });

  it('shows the storage quota problem when quota_exceeded is answered with 429', async () => {
    data.requestUpload.mockRejectedValue(
      new ApiRequestError({
        kind: 'rate_limited',
        status: 429,
        code: 'quota_exceeded',
        message: 'quota',
        requestId: null,
        retryable: false,
        details: [],
        retryAfterSeconds: null,
      }),
    );
    store.add('rc1', [file('shot.png', 'image/png')]);
    await vi.waitFor(() => expect(store.files('rc1')[0]?.phase).toBe('refused'));
    const item = store.files('rc1')[0];
    expect(item?.phase).toBe('refused');
    expect(item?.problem?.reason).toBe('quota');
    expect(fileProblemText('quota')).toBe('The storage quota is used up.');
  });

  it('maps a download refusal and never stores the URL', async () => {
    data.getArtifactDownloadUrl.mockRejectedValue(
      new ApiRequestError({
        kind: 'forbidden',
        status: 403,
        code: 'sensitivity_forbidden',
        message: 'no',
        requestId: null,
        retryable: false,
        details: [],
        retryAfterSeconds: null,
      }),
    );
    await store.download('a1');
    expect(store.downloadProblem()?.kind).toBe('sensitivity-forbidden');
    expect(store.downloading()).toBeNull();
  });

  it('opens the signed URL in a new tab without opener or referrer and says started', async () => {
    data.getArtifactDownloadUrl.mockResolvedValue({ download_url: 'https://files.test/signed' });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      expect(this.target).toBe('_blank');
      expect(this.rel).toBe('noopener noreferrer');
      expect(this.referrerPolicy).toBe('no-referrer');
      expect(this.href).toBe('https://files.test/signed');
    });
    const fetchSpy = vi.fn();
    vi.stubGlobal('fetch', fetchSpy);
    try {
      await store.download('a1');
      expect(click).toHaveBeenCalledTimes(1);
      expect(fetchSpy).not.toHaveBeenCalled();
      expect(store.downloadStarted()).toBe('a1');
      expect(store.downloading()).toBeNull();
      expect(handlers.onDownloadStarted).toHaveBeenCalledTimes(1);
      expect(handlers.onSettled).not.toHaveBeenCalled();
    } finally {
      click.mockRestore();
      vi.unstubAllGlobals();
    }
  });
});
