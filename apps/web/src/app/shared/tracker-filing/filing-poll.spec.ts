// A status read that refuses is kept on the reserved result with its own words, never as "nothing
// was filed"; close aborts a preview or poll, never a sent create, and an answer restarts polling.
import {
  computed,
  createEnvironmentInjector,
  EnvironmentInjector,
  provideZonelessChangeDetection,
} from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import type {
  TrackerIssueCreateResponse,
  TrackerIssueOperationDto,
  TrackerIssuePreviewDto,
} from '@evidgate/sdk';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { TrackerFilingDataService } from '../../core/data/tracker-filing-data.service';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import type { FilingSource } from './filing-model';
import { answerLostText, failedWithId, FILING_COPY } from './filing.copy';
import { FilingStore, POLL_INTERVAL_MS, POLL_LIMIT } from './filing.store';
import { filingView } from './filing-view';

const SOURCE: FilingSource = { kind: 'manual_result', manualResultId: 'r1' };
const CONNECTIONS = [{ id: 'c1', provider: 'linear' as const }];

function failure(over: Partial<ApiError>): ApiRequestError {
  return new ApiRequestError({
    kind: 'network',
    status: 0,
    code: 'x',
    message: 'm',
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
    ...over,
  });
}

function preview(hash = 'h1'): TrackerIssuePreviewDto {
  return {
    provider: 'linear',
    title: 'Title',
    description: 'Body',
    evidence_url: 'https://evidgate.test/e',
    content_hash: hash,
  };
}

function created(over: Partial<TrackerIssueCreateResponse> = {}): TrackerIssueCreateResponse {
  return {
    id: 'op-1',
    connection_id: 'c1',
    state: 'created',
    refusal_reason: null,
    issue_key: 'LIN-1',
    tracker_item_id: 'item-1',
    reserved_at: '2026-12-24T10:00:00Z',
    already_filed: false,
    ...over,
  };
}

function readDto(over: Partial<TrackerIssueOperationDto> = {}): TrackerIssueOperationDto {
  return {
    id: 'op-1',
    connection_id: 'c1',
    state: 'reserved',
    refusal_reason: null,
    issue_key: null,
    tracker_item_id: null,
    reserved_at: '2026-12-24T10:00:00Z',
    ...over,
  };
}

async function flush(): Promise<void> {
  await Promise.resolve();
  await Promise.resolve();
}

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

function setup() {
  const data = {
    preview: vi.fn<TrackerFilingDataService['preview']>(),
    create: vi.fn<TrackerFilingDataService['create']>(),
    read: vi.fn<TrackerFilingDataService['read']>(),
    issueUrl: vi.fn<TrackerFilingDataService['issueUrl']>(),
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      FilingStore,
      { provide: TrackerFilingDataService, useValue: data },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          allowsMutation: () => true,
          canMutate: computed(() => true),
          narrow: computed(() => false),
        },
      },
    ],
  });
  data.issueUrl.mockResolvedValue(null);
  const child = createEnvironmentInjector([FilingStore], TestBed.inject(EnvironmentInjector));
  return { store: child.get(FilingStore), data, destroy: () => child.destroy() };
}

async function atConfirm() {
  const env = setup();
  env.data.preview.mockResolvedValue(preview());
  env.store.start('p1', SOURCE, CONNECTIONS);
  await vi.waitFor(() => expect(env.store.phase().kind).toBe('confirm'));
  return env;
}

async function reserved() {
  const env = await atConfirm();
  env.data.create.mockResolvedValueOnce(
    created({ state: 'reserved', issue_key: null, tracker_item_id: null }),
  );
  await env.store.confirm();
  expect(env.store.phase().kind).toBe('result');
  return env;
}

type Data = ReturnType<typeof setup>['data'];

function argAt(data: Data, call: number, index: number): unknown {
  const args = data.create.mock.calls[call];
  if (!args) throw new Error('missing create call ' + call);
  return args[index];
}

function hashAt(data: Data, call: number): unknown {
  return argAt(data, call, 2);
}

function keyAt(data: Data, call: number): unknown {
  return argAt(data, call, 3);
}

describe('FilingStore poll and close', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('aborts an in-flight preview on close and writes nothing when it lands', async () => {
    const { store, data } = setup();
    const pending = deferred<TrackerIssuePreviewDto>();
    const seen: { signal: AbortSignal | undefined } = { signal: undefined };
    data.preview.mockImplementationOnce((_project, _body, given) => {
      seen.signal = given;
      return pending.promise;
    });
    store.start('p1', SOURCE, CONNECTIONS);
    expect(store.phase().kind).toBe('previewing');
    expect(seen.signal?.aborted).toBe(false);
    store.close();
    expect(seen.signal?.aborted).toBe(true);
    pending.resolve(preview());
    await flush();
    expect(store.phase().kind).toBe('idle');
    expect(store.preview()).toBeNull();
    expect(data.create).not.toHaveBeenCalled();
  });

  it('aborts an in-flight status poll on close and writes nothing when it lands', async () => {
    vi.useFakeTimers();
    const { store, data } = await reserved();
    const pending = deferred<TrackerIssueOperationDto>();
    const seen: { signal: AbortSignal | undefined } = { signal: undefined };
    data.read.mockImplementationOnce((_project, _operation, given) => {
      seen.signal = given;
      return pending.promise;
    });
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    expect(data.read).toHaveBeenCalledTimes(1);
    expect(seen.signal?.aborted).toBe(false);
    store.close();
    expect(seen.signal?.aborted).toBe(true);
    pending.resolve(readDto());
    await flush();
    expect(store.phase().kind).toBe('idle');
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS * 3);
    expect(data.read).toHaveBeenCalledTimes(1);
  });

  it('does not abort an already-sent create on close and lets it settle ignored', async () => {
    const { store, data } = await atConfirm();
    const pending = deferred<TrackerIssueCreateResponse>();
    data.create.mockReturnValueOnce(pending.promise);
    const sending = store.confirm();
    expect(data.create).toHaveBeenCalledTimes(1);
    // A sent create carries no abort signal, so closing cannot cancel a request the tracker got.
    expect(argAt(data, 0, 4)).toBeUndefined();
    store.close();
    pending.resolve(created());
    await sending;
    expect(store.phase().kind).toBe('idle');
  });

  it('keeps a 404 poll refusal on the result with its own words', async () => {
    vi.useFakeTimers();
    const { store, data } = await reserved();
    data.read.mockRejectedValueOnce(failure({ kind: 'not_found', status: 404 }));
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.polling).toBe(false);
    expect(phase.refusal).toEqual({ kind: 'not_found' });
    const view = filingView(phase, 'linear', store.unanswered());
    expect(view.notice?.title).toBe(FILING_COPY.notFound);
    expect(view.notice?.detail).toBeNull();
    expect(view.retryAfter).toBeNull();
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS * 3);
    expect(data.read).toHaveBeenCalledTimes(1);
  });

  it('waits out a 429 poll refusal, then re-reads only on retry', async () => {
    vi.useFakeTimers();
    const { store, data } = await reserved();
    data.read.mockRejectedValueOnce(
      failure({ kind: 'rate_limited', status: 429, retryAfterSeconds: 5 }),
    );
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    let phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.refusal).toEqual({ kind: 'throttled', retryAfterSeconds: 5 });
    const throttled = filingView(phase, 'linear', store.unanswered());
    expect(throttled.retryAfter).toEqual({ seconds: 5 });
    expect(throttled.notice).not.toBeNull();
    expect(throttled.action).toBeNull();
    expect(store.retryReady()).toBe(false);
    await vi.advanceTimersByTimeAsync(2000);
    await store.retry();
    expect(data.read).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(3000);
    expect(store.retryReady()).toBe(true);
    data.read.mockResolvedValueOnce(
      readDto({ state: 'created', issue_key: 'LIN-9', tracker_item_id: 'item-9' }),
    );
    await store.retry();
    expect(data.read).toHaveBeenCalledTimes(2);
    phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.polling).toBe(false);
    expect(phase.refusal).toBeNull();
    expect(phase.filing.state).toBe('created');
  });

  it('keeps a 503 poll refusal as read-lost wording and keeps the key and frozen request', async () => {
    vi.useFakeTimers();
    const { store, data } = await reserved();
    data.read.mockRejectedValueOnce(failure({ kind: 'unavailable', status: 503 }));
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.polling).toBe(false);
    expect(phase.refusal).toEqual({ kind: 'lost' });
    const view = filingView(phase, 'linear', store.unanswered());
    expect(view.notice?.title).toBe(FILING_COPY.readLost);
    expect(view.notice?.detail).toBe(answerLostText('Linear'));
    expect(view.notice?.detail).not.toBe(FILING_COPY.nothingFiled);
    expect(view.action).toBe('checkAgain');

    data.create.mockResolvedValueOnce(created({ already_filed: true }));
    await store.checkAgain();
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(keyAt(data, 1)).toBe(keyAt(data, 0));
    expect(hashAt(data, 1)).toBe(hashAt(data, 0));
    expect(argAt(data, 1, 1)).toEqual(argAt(data, 0, 1));
  });

  it('keeps an unknown poll refusal with a neutral sentence and its request id', async () => {
    vi.useFakeTimers();
    const { store, data } = await reserved();
    data.read.mockRejectedValueOnce(
      failure({ kind: 'conflict', status: 409, code: 'tracker_unknown_code' }),
    );
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.refusal).toEqual({ kind: 'other', requestId: 'req-1' });
    const view = filingView(phase, 'linear', store.unanswered());
    expect(view.notice?.title).toBe(failedWithId('req-1'));
    expect(view.notice?.detail).toBeNull();
    expect(view.action).toBe('checkAgain');
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS * 3);
    expect(data.read).toHaveBeenCalledTimes(1);
  });

  it('starts a full poll run again after an answer ended the first one', async () => {
    vi.useFakeTimers();
    const { store, data } = await reserved();
    data.read.mockResolvedValueOnce(
      readDto({ state: 'unknown', issue_key: null, tracker_item_id: null }),
    );
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    expect(store.busy()).toBe(false);
    data.create.mockResolvedValueOnce(
      created({ state: 'reserved', issue_key: null, tracker_item_id: null }),
    );
    data.read.mockResolvedValue(readDto());
    await store.checkAgain();
    for (let step = 0; step < POLL_LIMIT; step += 1) {
      await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    }
    expect(data.read).toHaveBeenCalledTimes(1 + POLL_LIMIT);
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.polling).toBe(false);
  });
});
