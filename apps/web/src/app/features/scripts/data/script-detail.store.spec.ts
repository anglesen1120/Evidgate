import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { GeneratedScriptDetailDto, ScriptRetireReason } from '@evidgate/sdk';

import {
  GeneratedScriptsDataService,
  type GeneratedScriptHead,
  type GeneratedScriptSource,
} from '../../../core/data/generated-scripts-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import type { Intent } from '../../../core/http/intent';
import { ScriptDetailStore } from './script-detail.store';

const CASE = { id: '018f0000-0000-7000-8000-00000000c001', code: 'AUTH-001', version_no: 2 };
const SOURCE_TEXT = 'await page.getByRole("button", { name: "Sign in" }).click();';

function detail(patch: Partial<GeneratedScriptDetailDto> = {}): GeneratedScriptDetailDto {
  return {
    script_id: 's-1',
    manual_case: CASE,
    environment_key: 'staging',
    state: 'draft',
    version: 4,
    content_hash: 'sha256:stored',
    lint_state: 'passed',
    revision: { state: 'none' },
    steps: [],
    created_at: '2026-12-01T00:00:00Z',
    stability: { signal: 'no_evidence', runs: [] },
    ...patch,
  };
}

function source(etag = '"4"', contentHash = 'sha256:shown'): GeneratedScriptSource {
  return {
    content: { script_id: 's-1', content_hash: contentHash, content: SOURCE_TEXT },
    etag,
  };
}

function refusal(kind: ApiError['kind'], status: number, patch: Partial<ApiError> = {}) {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Refused.',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...patch,
  });
}

function conflict(reason: string, patch: Partial<ApiError> = {}) {
  return refusal('conflict', 409, {
    code: 'invalid_transition',
    details: [{ reason }],
    ...patch,
  });
}

// `Promise.withResolvers` is ES2024 and this project's lib is ES2022.
function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

describe('ScriptDetailStore', () => {
  const read =
    vi.fn<
      (projectId: string, scriptId: string, signal?: AbortSignal) => Promise<GeneratedScriptHead>
    >();
  const content =
    vi.fn<
      (projectId: string, scriptId: string, signal?: AbortSignal) => Promise<GeneratedScriptSource>
    >();
  const approve =
    vi.fn<
      (
        projectId: string,
        scriptId: string,
        hash: string,
        etag: string,
        intent: Intent,
      ) => Promise<unknown>
    >();
  const check =
    vi.fn<(projectId: string, scriptId: string, intent: Intent) => Promise<{ changed: boolean }>>();
  const activate =
    vi.fn<
      (
        projectId: string,
        scriptId: string,
        etag: string,
        intent: Intent,
      ) => Promise<{ changed: boolean }>
    >();
  const retire =
    vi.fn<
      (
        projectId: string,
        scriptId: string,
        reason: ScriptRetireReason,
        intent: Intent,
      ) => Promise<{ changed: boolean }>
    >();

  function store(): InstanceType<typeof ScriptDetailStore> {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ScriptDetailStore,
        {
          provide: GeneratedScriptsDataService,
          useValue: { read, content, approve, checkStability: check, activate, retire },
        },
      ],
    });
    return TestBed.inject(ScriptDetailStore);
  }

  beforeEach(() => {
    read.mockReset();
    content.mockReset();
    approve.mockReset();
    check.mockReset();
    activate.mockReset();
    retire.mockReset();
    read.mockResolvedValue({ script: detail(), etag: '"4"' });
    content.mockResolvedValue(source());
    check.mockResolvedValue({ changed: false });
    activate.mockResolvedValue({ changed: true });
    retire.mockResolvedValue({ changed: true });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function opened(): Promise<InstanceType<typeof ScriptDetailStore>> {
    const s = store();
    await s.open('p-1', 's-1');
    return s;
  }

  it('opens the detail with its ETag and keeps the source closed', async () => {
    const s = await opened();
    expect(read).toHaveBeenCalledWith('p-1', 's-1', expect.any(AbortSignal));
    expect(s.status()).toBe('ready');
    expect(s.script()?.script_id).toBe('s-1');
    expect(s.etag()).toBe('"4"');
    expect(s.sourceStatus()).toBe('closed');
    expect(s.source()).toBeNull();
    expect(s.sourceCurrent()).toBe(false);
  });

  it('states a first-load refusal', async () => {
    read.mockRejectedValueOnce(refusal('not_found', 404));
    const s = store();
    await s.open('p-1', 'missing');
    expect(s.status()).toBe('error');
    expect(s.loadError()?.kind).toBe('not_found');
  });

  it('shows the stored source only as text with its hash and ETag', async () => {
    const s = await opened();
    await s.showSource();
    expect(content).toHaveBeenCalledWith('p-1', 's-1', expect.any(AbortSignal));
    expect(s.sourceStatus()).toBe('shown');
    expect(s.source()).toEqual({ text: SOURCE_TEXT, contentHash: 'sha256:shown', etag: '"4"' });
    expect(s.sourceCurrent()).toBe(true);
  });

  it('states a source refusal and returns to closed on hide', async () => {
    content.mockRejectedValueOnce(refusal('unavailable', 503));
    const s = await opened();
    await s.showSource();
    expect(s.sourceStatus()).toBe('error');
    expect(s.sourceError()?.kind).toBe('unavailable');
    expect(s.source()).toBeNull();
    s.hideSource();
    expect(s.sourceStatus()).toBe('closed');
    expect(s.sourceError()).toBeNull();
  });

  it('approves with exactly the hash and ETag of the source on screen', async () => {
    content.mockResolvedValueOnce(source('"4"', 'sha256:screen'));
    approve.mockResolvedValue({});
    const s = await opened();
    await s.showSource();
    await s.approve();
    expect(approve).toHaveBeenCalledTimes(1);
    expect(approve).toHaveBeenCalledWith('p-1', 's-1', 'sha256:screen', '"4"', expect.anything());
    expect(s.outcome()).toMatchObject({ kind: 'done', action: 'approve', changed: true });
  });

  it('sends nothing when the source is not shown', async () => {
    const s = await opened();
    await s.approve();
    expect(approve).not.toHaveBeenCalled();
    expect(s.outcome()).toBeNull();
    await s.showSource();
    s.hideSource();
    await s.approve();
    expect(approve).not.toHaveBeenCalled();
  });

  it('sends nothing when the source ETag differs from the detail ETag', async () => {
    content.mockResolvedValueOnce(source('"3"'));
    const s = await opened();
    await s.showSource();
    expect(s.sourceCurrent()).toBe(false);
    await s.approve();
    expect(approve).not.toHaveBeenCalled();
    expect(s.outcome()).toEqual({ kind: 'stale', action: 'approve', error: null });
  });

  it('re-reads the detail after a write and closes the source once its ETag is no longer current', async () => {
    read.mockResolvedValueOnce({ script: detail(), etag: '"4"' });
    read.mockResolvedValueOnce({
      script: detail({ revision: { state: 'approved' }, version: 5 }),
      etag: '"5"',
    });
    approve.mockResolvedValue({});
    const s = await opened();
    await s.showSource();
    await s.approve();
    expect(read).toHaveBeenCalledTimes(2);
    expect(s.etag()).toBe('"5"');
    expect(s.sourceStatus()).toBe('closed');
    expect(s.source()).toBeNull();
    expect(s.outcome()).toMatchObject({ kind: 'done', action: 'approve', changed: true });
  });

  it('keeps the source shown when a successful write leaves its ETag current', async () => {
    const s = await opened();
    await s.showSource();
    await s.activate();
    expect(activate).toHaveBeenCalledWith('p-1', 's-1', '"4"', expect.anything());
    expect(read).toHaveBeenCalledTimes(2);
    expect(s.sourceStatus()).toBe('shown');
    expect(s.sourceCurrent()).toBe(true);
    expect(s.outcome()).toMatchObject({ kind: 'done', action: 'activate', changed: true });
  });

  it('keeps script and source on screen after a 412 refusal', async () => {
    const stale = refusal('precondition_failed', 412, { code: 'precondition_failed' });
    activate.mockRejectedValueOnce(stale);
    const s = await opened();
    await s.showSource();
    await s.activate();
    expect(s.outcome()).toEqual({ kind: 'stale', action: 'activate', error: stale.error });
    expect(s.script()?.script_id).toBe('s-1');
    expect(s.etag()).toBe('"4"');
    expect(s.sourceStatus()).toBe('shown');
    expect(s.source()?.text).toBe(SOURCE_TEXT);
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('surfaces a 422 hash mismatch as stale and keeps script and source', async () => {
    const mismatch = refusal('validation', 422, {
      code: 'validation_failed',
      details: [{ path: '/content_hash', reason: 'hash_mismatch' }],
    });
    approve.mockRejectedValueOnce(mismatch);
    const s = await opened();
    await s.showSource();
    await s.approve();
    expect(s.outcome()).toEqual({ kind: 'stale', action: 'approve', error: mismatch.error });
    expect(s.sourceStatus()).toBe('shown');
    expect(s.script()?.script_id).toBe('s-1');
  });

  it('keeps script and source on screen after a 409 invalid transition', async () => {
    approve.mockRejectedValueOnce(conflict('lint_failed'));
    const s = await opened();
    await s.showSource();
    await s.approve();
    expect(s.outcome()).toEqual({
      kind: 'refused',
      action: 'approve',
      error: conflict('lint_failed').error,
    });
    expect(s.sourceStatus()).toBe('shown');
    expect(s.script()?.script_id).toBe('s-1');
  });

  it.each(['script_retired', 'unbound_steps', 'lint_failed', 'case_not_approved'])(
    'surfaces the 409 reason %s of approve',
    async (reason) => {
      approve.mockRejectedValueOnce(conflict(reason));
      const s = await opened();
      await s.showSource();
      await s.approve();
      const outcome = s.outcome();
      expect(outcome?.kind).toBe('refused');
      if (outcome?.kind !== 'refused') return;
      expect(outcome.error.details.map((d) => d.reason)).toEqual([reason]);
    },
  );

  it('surfaces stability_insufficient details with reason, limit and actual', async () => {
    const insufficient = conflict('no_counted_runs', {
      code: 'stability_insufficient',
      details: [{ path: '/stability', reason: 'no_counted_runs', limit: 3, actual: 0 }],
    });
    activate.mockRejectedValueOnce(insufficient);
    const s = await opened();
    await s.activate();
    const outcome = s.outcome();
    expect(outcome?.kind).toBe('refused');
    if (outcome?.kind !== 'refused') return;
    expect(outcome.error.details).toEqual([
      { path: '/stability', reason: 'no_counted_runs', limit: 3, actual: 0 },
    ]);
  });

  it('surfaces an idempotency conflict as a refusal', async () => {
    check.mockRejectedValueOnce(
      refusal('idempotency_conflict', 409, { code: 'idempotency_conflict' }),
    );
    const s = await opened();
    await s.checkStability();
    const outcome = s.outcome();
    expect(outcome?.kind).toBe('refused');
    if (outcome?.kind !== 'refused') return;
    expect(outcome.error.code).toBe('idempotency_conflict');
  });

  it.each([
    ['an internal error', refusal('unexpected', 500)],
    ['a gateway timeout', refusal('unavailable', 504, { code: 'envelope_missing' })],
    ['a 503 without an envelope', refusal('unavailable', 503, { code: 'envelope_missing' })],
  ])('states %s on a write as unknown and keeps its intent', async (_name, lost) => {
    check.mockRejectedValueOnce(lost).mockResolvedValueOnce({ changed: false });
    const s = await opened();
    await s.checkStability();
    expect(s.outcome()?.kind).toBe('unknown');
    await s.checkStability();
    expect(check.mock.calls[1]?.at(-1)).toBe(check.mock.calls[0]?.at(-1));
  });

  it('reuses one intent through network, timeout and 503 retries, then starts fresh', async () => {
    check
      .mockRejectedValueOnce(refusal('network', 0, { retryable: true }))
      .mockRejectedValueOnce(refusal('timeout', 0, { retryable: true }))
      .mockRejectedValueOnce(refusal('unavailable', 503, { retryable: true }))
      .mockResolvedValueOnce({ changed: false })
      .mockRejectedValueOnce(conflict('unbound_steps'))
      .mockResolvedValueOnce({ changed: false });
    const s = await opened();
    await s.checkStability();
    expect(s.outcome()?.kind).toBe('unknown');
    await s.checkStability();
    expect(s.outcome()?.kind).toBe('unknown');
    await s.checkStability();
    expect(s.outcome()?.kind).toBe('refused');
    await s.checkStability();
    expect(s.outcome()?.kind).toBe('done');
    await s.checkStability();
    expect(s.outcome()?.kind).toBe('refused');
    await s.checkStability();
    const keys = check.mock.calls.map((call) => call[2].idempotencyKey);
    expect(keys).toHaveLength(6);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).toBe(keys[0]);
    expect(keys[3]).toBe(keys[0]);
    expect(keys[4]).not.toBe(keys[3]);
    expect(keys[5]).not.toBe(keys[4]);
  });

  it('never resends a failed write on its own', async () => {
    check.mockRejectedValueOnce(refusal('network', 0, { retryable: true }));
    const s = await opened();
    await s.checkStability();
    expect(check).toHaveBeenCalledTimes(1);
    expect(s.pending()).toBeNull();
  });

  it('retires a flaky script with the reason and re-reads the detail', async () => {
    read.mockResolvedValueOnce({ script: detail({ state: 'flaky' }), etag: '"4"' });
    read.mockResolvedValueOnce({
      script: detail({ state: 'retired', retired_at: '2026-12-02T00:00:00Z' }),
      etag: '"5"',
    });
    const s = await opened();
    await s.retire('superseded');
    expect(retire).toHaveBeenCalledWith('p-1', 's-1', 'superseded', expect.anything());
    expect(s.outcome()).toMatchObject({ kind: 'done', action: 'retire', changed: true });
    expect(s.etag()).toBe('"5"');
  });

  it('offers no action the served state does not allow', async () => {
    read.mockResolvedValueOnce({
      script: detail({ state: 'retired', revision: { state: 'approved' } }),
      etag: '"4"',
    });
    const s = await opened();
    await s.showSource();
    await s.approve();
    await s.checkStability();
    await s.activate();
    await s.retire('withdrawn');
    expect(approve).not.toHaveBeenCalled();
    expect(check).not.toHaveBeenCalled();
    expect(activate).not.toHaveBeenCalled();
    expect(retire).not.toHaveBeenCalled();
  });

  it('reloads the detail, clears the outcome and closes the source until opened again', async () => {
    approve.mockResolvedValue({});
    const s = await opened();
    await s.showSource();
    await s.approve();
    expect(s.sourceStatus()).toBe('shown');
    expect(s.outcome()).not.toBeNull();
    await s.reload();
    expect(s.sourceStatus()).toBe('closed');
    expect(s.source()).toBeNull();
    expect(s.outcome()).toBeNull();
    expect(read).toHaveBeenCalledTimes(3);
    await s.approve();
    expect(approve).toHaveBeenCalledTimes(1);
  });

  it('clears the source on close and aborts reads in flight', async () => {
    const pendingRead = deferred<GeneratedScriptHead>();
    const signals: AbortSignal[] = [];
    read.mockImplementationOnce((_p, _s, signal) => {
      if (signal !== undefined) signals.push(signal);
      return pendingRead.promise;
    });
    const s = store();
    const opening = s.open('p-1', 's-1');
    s.close();
    expect(signals[0]?.aborted).toBe(true);
    pendingRead.resolve({ script: detail(), etag: '"4"' });
    await opening;
    expect(s.status()).toBe('loading');
    expect(s.script()).toBeNull();
    expect(s.source()).toBeNull();
    expect(s.sourceStatus()).toBe('closed');
  });

  it('keeps the source text out of history and web storage', async () => {
    const replace = vi.spyOn(history, 'replaceState');
    const push = vi.spyOn(history, 'pushState');
    const local = vi.spyOn(Storage.prototype, 'setItem');
    const s = await opened();
    await s.showSource();
    expect(replace).not.toHaveBeenCalled();
    expect(push).not.toHaveBeenCalled();
    expect(local).not.toHaveBeenCalled();
    replace.mockRestore();
    push.mockRestore();
    local.mockRestore();
  });
});
