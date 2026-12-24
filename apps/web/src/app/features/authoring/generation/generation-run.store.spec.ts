import { TestBed } from '@angular/core/testing';
import type { GenerationDetailDto } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { POLL_FAST_MS, POLL_STOP_AFTER_MS } from '../../../shared/time/poll-cadence';
import { GenerationRunStore } from './generation-run.store';
import { outputRef } from './generation-stages.testing';
import { deferred } from './generation.testing';

function detail(
  state: GenerationDetailDto['state'],
  stage: GenerationDetailDto['progress']['stage'],
  outcome: GenerationDetailDto['outcome_code'] = null,
): GenerationDetailDto {
  return {
    generation_id: 'g1',
    version: 2,
    action: 'checklist',
    state,
    outcome_code: outcome,
    progress: { stage, eta_class: null },
    cache_hit: false,
    cost_micro: null,
    created_at: '2026-12-23T00:00:00Z',
    started_at: null,
    finished_at: null,
    ai_run_id: null,
    ai_settings_ref: {},
    role_profile_ref: {},
    prompt_version: 'p1',
    output_schema_version: '1',
    model: 'm1',
    model_tier: 'small',
    input_hash: 'h1',
    output_refs: [],
    accepted_refs: [],
  };
}

function apiFailure(overrides: Partial<ApiError> = {}): ApiRequestError {
  return new ApiRequestError({
    kind: 'unavailable',
    status: 503,
    code: 'unavailable',
    message: 'busy',
    requestId: 'r1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
    ...overrides,
  });
}

describe('GenerationRunStore', () => {
  const read = vi.fn<AuthoringGenerationDataService['read']>();
  const cancel = vi.fn<AuthoringGenerationDataService['cancel']>();
  let store: InstanceType<typeof GenerationRunStore>;
  let hidden = false;

  function setHidden(value: boolean): void {
    hidden = value;
    document.dispatchEvent(new Event('visibilitychange'));
  }

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    hidden = false;
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
    read.mockReset().mockResolvedValue({
      detail: detail('queued', 'queued'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    cancel.mockReset();
    TestBed.configureTestingModule({
      providers: [
        GenerationRunStore,
        { provide: AuthoringGenerationDataService, useValue: { read, cancel } },
      ],
    });
    store = TestBed.inject(GenerationRunStore);
    store.configure({ locale: 'en', canGenerate: true, narrow: false });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.useRealTimers();
    Reflect.deleteProperty(document, 'hidden');
  });

  async function flush(): Promise<void> {
    await vi.advanceTimersByTimeAsync(0);
  }

  it('polls a live run, honours Retry-After and announces only state or stage transitions', async () => {
    read.mockResolvedValueOnce({
      detail: detail('queued', 'queued'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    store.watch('project-1', 'g1');
    await flush();
    expect(store.detail()?.state).toBe('queued');
    const queuedAnnouncement = store.announcement();
    expect(queuedAnnouncement).toContain('queued');

    read.mockResolvedValueOnce({
      detail: detail('running', 'generate'),
      etag: '"3"',
      retryAfterSeconds: null,
    });
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS);
    expect(read).toHaveBeenCalledTimes(2);
    const runningAnnouncement = store.announcement();
    expect(runningAnnouncement).toContain('running');
    expect(runningAnnouncement).not.toBe(queuedAnnouncement);

    read.mockResolvedValueOnce({
      detail: detail('running', 'generate'),
      etag: '"4"',
      retryAfterSeconds: null,
    });
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS);
    expect(store.announcement()).toBe(runningAnnouncement);

    read.mockRejectedValueOnce(
      apiFailure({ kind: 'rate_limited', status: 429, code: 'rate_limited', retryAfterSeconds: 5 }),
    );
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS);
    expect(store.waiting()).toBe(true);
    expect(store.error()?.kind).toBe('rate_limited');
    const callsAfterLimit = read.mock.calls.length;
    await vi.advanceTimersByTimeAsync(4_000);
    expect(read).toHaveBeenCalledTimes(callsAfterLimit);
    read.mockResolvedValueOnce({
      detail: detail('succeeded', 'validate', 'ok'),
      etag: '"5"',
      retryAfterSeconds: null,
    });
    await vi.advanceTimersByTimeAsync(1_000);
    expect(read).toHaveBeenCalledTimes(callsAfterLimit + 1);
    expect(store.detail()?.state).toBe('succeeded');
    expect(store.announcement()).toContain('successfully');
    const settledCalls = read.mock.calls.length;
    await vi.advanceTimersByTimeAsync(60_000);
    expect(read).toHaveBeenCalledTimes(settledCalls);
  });

  it('pauses while the document is hidden and polls once on return with a change announced once', async () => {
    store.watch('project-1', 'g1');
    await flush();
    expect(read).toHaveBeenCalledTimes(1);
    const before = store.announcement();

    setHidden(true);
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS * 5);
    expect(read).toHaveBeenCalledTimes(1);

    read.mockResolvedValueOnce({
      detail: detail('running', 'generate'),
      etag: '"3"',
      retryAfterSeconds: null,
    });
    setHidden(false);
    await flush();
    expect(read).toHaveBeenCalledTimes(2);
    expect(store.announcement()).toContain('running');
    expect(store.announcement()).not.toBe(before);
    const afterReturn = store.announcement();

    read.mockResolvedValueOnce({
      detail: detail('running', 'generate'),
      etag: '"4"',
      retryAfterSeconds: null,
    });
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS);
    expect(store.announcement()).toBe(afterReturn);
  });

  it('stops after 15 minutes with a still-running state and refreshes manually', async () => {
    read.mockResolvedValue({
      detail: detail('running', 'generate'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    store.watch('project-1', 'g1');
    await flush();
    await vi.advanceTimersByTimeAsync(POLL_STOP_AFTER_MS + 60_000);
    expect(store.stillRunning()).toBe(true);
    const stoppedCalls = read.mock.calls.length;
    await vi.advanceTimersByTimeAsync(POLL_STOP_AFTER_MS);
    expect(read).toHaveBeenCalledTimes(stoppedCalls);

    await store.refresh();
    expect(store.stillRunning()).toBe(false);
    expect(read).toHaveBeenCalledTimes(stoppedCalls + 1);
  });

  it('stops polling on route leave and on a terminal read failure', async () => {
    store.watch('project-1', 'g1');
    await flush();
    store.stop();
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS * 5);
    expect(read).toHaveBeenCalledTimes(1);

    read.mockRejectedValueOnce(
      apiFailure({ kind: 'forbidden', status: 403, code: 'forbidden', retryable: false }),
    );
    store.watch('project-1', 'g2');
    await flush();
    expect(store.error()?.kind).toBe('forbidden');
    expect(store.detail()).toBeNull();
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS * 5);
    expect(read).toHaveBeenCalledTimes(2);
  });

  it('cancels a live run once, with write access and an Idempotency-Key', async () => {
    read.mockResolvedValue({
      detail: detail('running', 'generate'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    store.watch('project-1', 'g1');
    await flush();
    expect(store.canCancel()).toBe(true);
    const pending = deferred<{ state: 'canceled'; changed: boolean }>();
    cancel.mockReturnValueOnce(pending.promise);
    const first = store.cancel();
    const second = store.cancel();
    expect(await second).toBeNull();
    expect(cancel).toHaveBeenCalledTimes(1);
    expect(cancel.mock.calls[0]?.[0]).toBe('project-1');
    expect(cancel.mock.calls[0]?.[1]).toBe('g1');
    expect(cancel.mock.calls[0]?.[2]).toMatch(/^[0-9a-f-]{36}$/);
    pending.resolve({ state: 'canceled', changed: true });
    expect(await first).toEqual({ state: 'canceled', changed: true });
    expect(store.detail()?.state).toBe('canceled');
    expect(store.canCancel()).toBe(false);
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS * 5);
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('publishes a run that finished before the cancel only from a full read', async () => {
    read.mockResolvedValue({
      detail: detail('running', 'generate'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    store.watch('project-1', 'g1');
    await flush();
    cancel.mockResolvedValueOnce({ state: 'succeeded', changed: false });
    await store.cancel();
    expect(store.detail()?.state).toBe('running');
    expect(store.cancelUnchanged()).toBe(true);
    expect(store.canCancel()).toBe(false);

    read.mockRejectedValueOnce(apiFailure());
    await store.refresh();
    expect(store.error()?.kind).toBe('unavailable');
    expect(store.detail()?.state).toBe('running');

    const output_refs = [outputRef('checklist_item', 'c1')];
    read.mockResolvedValue({
      detail: { ...detail('succeeded', 'validate', 'ok'), output_refs },
      etag: '"3"',
      retryAfterSeconds: null,
    });
    await vi.advanceTimersByTimeAsync(POLL_FAST_MS);
    expect(store.detail()?.state).toBe('succeeded');
    expect(store.detail()?.output_refs).toEqual(output_refs);
    expect(store.error()).toBeNull();
  });

  it('holds cancel for the Retry-After of a failed cancel, across later polls', async () => {
    read.mockResolvedValue({
      detail: detail('running', 'generate'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    store.watch('project-1', 'g1');
    await flush();
    cancel.mockRejectedValueOnce(apiFailure({ retryAfterSeconds: 30 }));
    await store.cancel();
    expect(store.cancelWaiting()).toBe(true);

    await vi.advanceTimersByTimeAsync(POLL_FAST_MS * 2);
    expect(store.cancelWaiting()).toBe(true);
    expect(await store.cancel()).toBeNull();
    expect(cancel).toHaveBeenCalledTimes(1);

    await vi.advanceTimersByTimeAsync(30_000);
    expect(store.cancelWaiting()).toBe(false);
    cancel.mockResolvedValueOnce({ state: 'canceled', changed: true });
    expect(await store.cancel()).toEqual({ state: 'canceled', changed: true });
  });

  it('refuses cancel without generate permission and keeps the run readable', async () => {
    read.mockResolvedValue({
      detail: detail('running', 'generate'),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    store.configure({ canGenerate: false });
    store.watch('project-1', 'g1');
    await flush();
    expect(await store.cancel()).toBeNull();
    expect(cancel).not.toHaveBeenCalled();
    expect(store.cancelRefusal()?.kind).toBe('missing_generate_permission');
  });
});
