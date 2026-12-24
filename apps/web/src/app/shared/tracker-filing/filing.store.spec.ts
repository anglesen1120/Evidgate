// The filing dialog's store: one call and one key per confirmed press, the same key and hash for
// Check again after a lost answer, a NEW key after a refusal or changed preview, 429 waits, bounded
// reserved polling, and nothing written after close, a project switch, or a lost session/right.
import {
  computed,
  createEnvironmentInjector,
  EnvironmentInjector,
  provideZonelessChangeDetection,
  signal,
} from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import type {
  TrackerIssueCreateResponse,
  TrackerIssueOperationDto,
  TrackerIssuePreviewDto,
} from '@evidgate/sdk';
import { TrackerFilingDataService } from '../../core/data/tracker-filing-data.service';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import type { FilingSource } from './filing-model';
import { FilingStore, POLL_INTERVAL_MS, POLL_LIMIT } from './filing.store';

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

function setup() {
  const data = {
    preview: vi.fn<TrackerFilingDataService['preview']>(),
    create: vi.fn<TrackerFilingDataService['create']>(),
    read: vi.fn<TrackerFilingDataService['read']>(),
    issueUrl: vi.fn<TrackerFilingDataService['issueUrl']>(),
  };
  const wide = signal(true);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      FilingStore,
      { provide: TrackerFilingDataService, useValue: data },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          allowsMutation: () => wide(),
          canMutate: computed(() => wide()),
          narrow: computed(() => !wide()),
        },
      },
    ],
  });
  data.issueUrl.mockResolvedValue(null);
  const child = createEnvironmentInjector([FilingStore], TestBed.inject(EnvironmentInjector));
  return { store: child.get(FilingStore), data, wide, destroy: () => child.destroy() };
}

async function atConfirm() {
  const env = setup();
  env.data.preview.mockResolvedValue(preview());
  env.store.start('p1', SOURCE, CONNECTIONS);
  await vi.waitFor(() => expect(env.store.phase().kind).toBe('confirm'));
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

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

describe('FilingStore', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('sends one call with one key when confirm is pressed twice in a row', async () => {
    const { store, data } = await atConfirm();
    const pending = deferred<TrackerIssueCreateResponse>();
    data.create.mockReturnValueOnce(pending.promise);

    const first = store.confirm();
    void store.confirm();
    expect(data.create).toHaveBeenCalledTimes(1);
    expect(hashAt(data, 0)).toBe('h1');
    expect(keyAt(data, 0)).toBeTruthy();
    expect(store.busy()).toBe(true);

    pending.resolve(created());
    await first;
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.filing).toMatchObject({
      state: 'created',
      issueKey: 'LIN-1',
      outcome: 'created',
      alreadyFiled: false,
      operationId: 'op-1',
    });
    expect(store.filedTick()).toBe(1);
  });

  it('keeps the same key and hash on Check again after a lost answer', async () => {
    const { store, data } = await atConfirm();
    data.create
      .mockRejectedValueOnce(failure({ kind: 'network', status: 0 }))
      .mockResolvedValueOnce(created({ already_filed: true }));

    await store.confirm();
    expect(store.phase().kind).toBe('answer_lost');
    await store.checkAgain();

    expect(data.create).toHaveBeenCalledTimes(2);
    expect(hashAt(data, 1)).toBe(hashAt(data, 0));
    expect(keyAt(data, 1)).toBe(keyAt(data, 0));
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    // Our own lost call was continued: neutral wording, never "already filed by someone else".
    expect(phase.filing.outcome).toBe('filed_neutral');
    expect(phase.filing.alreadyFiled).toBe(false);
  });

  it('reports already_filed only when the first answered attempt of the press said so', async () => {
    const { store, data } = await atConfirm();
    data.create.mockResolvedValueOnce(created({ already_filed: true }));
    await store.confirm();
    const phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind !== 'result') return;
    expect(phase.filing.outcome).toBe('already_filed');
    expect(phase.filing.alreadyFiled).toBe(true);
  });

  it('requires a NEW key for a new confirmation after a server refusal', async () => {
    const { store, data } = await atConfirm();
    data.create
      .mockResolvedValueOnce(
        created({
          state: 'refused',
          refusal_reason: 'provider_refused',
          issue_key: null,
          tracker_item_id: null,
        }),
      )
      .mockResolvedValueOnce(created());
    await store.confirm();
    const refused = store.phase();
    expect(refused.kind).toBe('result');
    if (refused.kind !== 'result') return;
    expect(refused.filing.state).toBe('refused');
    expect(refused.filing.refusalReason).toBe('provider_refused');

    await store.confirm();
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(keyAt(data, 1)).not.toBe(keyAt(data, 0));
    const after = store.phase();
    if (after.kind !== 'result') throw new Error('expected result');
    expect(after.filing.outcome).toBe('created');
  });

  it('reloads the preview when the server says preview_changed and asks again', async () => {
    const { store, data } = await atConfirm();
    data.preview.mockResolvedValueOnce(preview('h2'));
    data.create
      .mockRejectedValueOnce(
        failure({ kind: 'conflict', status: 409, code: 'tracker_preview_changed' }),
      )
      .mockResolvedValueOnce(created());

    await store.confirm();
    expect(data.preview).toHaveBeenCalledTimes(2);
    const phase = store.phase();
    expect(phase.kind).toBe('confirm');
    if (phase.kind !== 'confirm') return;
    expect(phase.changed).toBe(true);
    expect(phase.preview.contentHash).toBe('h2');
    expect(data.create).toHaveBeenCalledTimes(1);

    await store.confirm();
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(hashAt(data, 1)).toBe('h2');
    expect(keyAt(data, 1)).not.toBe(keyAt(data, 0));
  });

  it('reloads the preview when the source was superseded and asks again', async () => {
    const { store, data } = await atConfirm();
    data.preview.mockResolvedValueOnce(preview('h2'));
    data.create.mockRejectedValueOnce(
      failure({ kind: 'validation', status: 422, code: 'tracker_source_superseded' }),
    );
    await store.confirm();
    const phase = store.phase();
    expect(phase.kind).toBe('confirm');
    if (phase.kind !== 'confirm') return;
    expect(phase.changed).toBe(true);
    expect(data.create).toHaveBeenCalledTimes(1);
  });

  it('writes nothing when a create answer lands after close', async () => {
    const { store, data } = await atConfirm();
    const pending = deferred<TrackerIssueCreateResponse>();
    data.create.mockReturnValueOnce(pending.promise);
    const sending = store.confirm();
    store.close();
    pending.resolve(created());
    await sending;
    expect(store.phase().kind).toBe('idle');
    expect(store.filedTick()).toBe(0);
    expect(store.preview()).toBeNull();
  });

  it('writes nothing when a preview for the previous project lands after start reopened the dialog', async () => {
    const { store, data } = setup();
    const pending = deferred<TrackerIssuePreviewDto>();
    data.preview.mockReturnValueOnce(pending.promise);
    store.start('p1', SOURCE, CONNECTIONS);
    store.start('p2', SOURCE, []);
    pending.resolve(preview());
    await flush();
    expect(store.phase().kind).toBe('idle');
    expect(store.preview()).toBeNull();
    expect(store.projectId()).toBe('p2');
  });

  it('drops the preview and result from memory on a 403 or 401', async () => {
    for (const over of [
      { kind: 'forbidden' as const, status: 403 },
      { kind: 'unauthenticated' as const, status: 401 },
    ]) {
      TestBed.resetTestingModule();
      const { store, data } = await atConfirm();
      data.create.mockRejectedValueOnce(failure(over));
      await store.confirm();
      const phase = store.phase();
      expect(phase.kind).toBe('send_failed');
      if (phase.kind === 'send_failed') {
        expect(phase.refusal.kind).toBe(over.kind === 'forbidden' ? 'forbidden' : 'unauthorized');
      }
      expect(store.preview()).toBeNull();
      expect(store.filedTick()).toBe(0);
    }
  });

  it('gates a throttled retry behind the Retry-After wait and keeps the key', async () => {
    vi.useFakeTimers();
    const { store, data } = await atConfirm();
    data.create
      .mockRejectedValueOnce(failure({ kind: 'rate_limited', status: 429, retryAfterSeconds: 30 }))
      .mockResolvedValueOnce(created());
    await store.confirm();
    const phase = store.phase();
    expect(phase.kind).toBe('send_failed');
    if (phase.kind === 'send_failed') {
      expect(phase.refusal).toEqual({ kind: 'throttled', retryAfterSeconds: 30 });
    }
    expect(store.retryReady()).toBe(false);
    await store.retry();
    expect(data.create).toHaveBeenCalledTimes(1);

    vi.advanceTimersByTime(30_000);
    expect(store.retryReady()).toBe(true);
    await store.retry();
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(keyAt(data, 1)).toBe(keyAt(data, 0));
  });

  it('polls a reserved filing a bounded number of times, then offers the same Check again', async () => {
    vi.useFakeTimers();
    const { store, data } = await atConfirm();
    data.create
      .mockResolvedValueOnce(created({ state: 'reserved', issue_key: null, tracker_item_id: null }))
      .mockResolvedValueOnce(created());
    data.read.mockResolvedValue(readDto());
    await store.confirm();

    let phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind === 'result') expect(phase.polling).toBe(true);
    expect(store.busy()).toBe(true);

    for (let step = 0; step < POLL_LIMIT; step += 1) {
      await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    }
    expect(data.read).toHaveBeenCalledTimes(POLL_LIMIT);
    phase = store.phase();
    expect(phase.kind).toBe('result');
    if (phase.kind === 'result') expect(phase.polling).toBe(false);
    expect(store.busy()).toBe(false);

    await store.checkAgain();
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(keyAt(data, 1)).toBe(keyAt(data, 0));
  });

  it('clears a pending poll timer when the store is destroyed', async () => {
    vi.useFakeTimers();
    const { store, data, destroy } = await atConfirm();
    data.create.mockResolvedValueOnce(
      created({ state: 'reserved', issue_key: null, tracker_item_id: null }),
    );
    await store.confirm();
    expect(store.phase().kind).toBe('result');
    destroy();
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS * 3);
    expect(data.read).not.toHaveBeenCalled();
  });

  it('fills the issue URL only when the server-checked lookup answers one, else keeps null', async () => {
    const first = await atConfirm();
    first.data.issueUrl.mockResolvedValueOnce('https://linear.app/acme/issue/LIN-1');
    first.data.create.mockResolvedValueOnce(created());
    await first.store.confirm();
    await vi.waitFor(() => {
      const phase = first.store.phase();
      expect(phase.kind === 'result' ? phase.filing.url : null).toBe(
        'https://linear.app/acme/issue/LIN-1',
      );
    });

    TestBed.resetTestingModule();
    const second = await atConfirm();
    second.data.issueUrl.mockResolvedValueOnce(null);
    second.data.create.mockResolvedValueOnce(created());
    await second.store.confirm();
    await flush();
    const phase = second.store.phase();
    if (phase.kind !== 'result') throw new Error('expected result');
    expect(phase.filing.url).toBeNull();
    expect(phase.filing.issueKey).toBe('LIN-1');
  });

  it('keeps the phase and sends nothing when the viewport narrowed before Check again, then reuses the key when wide', async () => {
    const { store, data, wide } = await atConfirm();
    data.create
      .mockRejectedValueOnce(failure({ kind: 'timeout', status: 0 }))
      .mockResolvedValueOnce(created({ already_filed: true }));
    await store.confirm();
    expect(store.phase().kind).toBe('answer_lost');

    wide.set(false);
    await store.checkAgain();
    expect(data.create).toHaveBeenCalledTimes(1);
    expect(store.phase().kind).toBe('answer_lost');

    wide.set(true);
    await store.checkAgain();
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(keyAt(data, 1)).toBe(keyAt(data, 0));
    expect(hashAt(data, 1)).toBe(hashAt(data, 0));
  });

  it('refuses to confirm while the viewport is narrow', async () => {
    const { store, data, wide } = await atConfirm();
    wide.set(false);
    data.create.mockResolvedValueOnce(created());
    await store.confirm();
    expect(data.create).not.toHaveBeenCalled();
    expect(store.phase().kind).toBe('confirm');
  });
});
