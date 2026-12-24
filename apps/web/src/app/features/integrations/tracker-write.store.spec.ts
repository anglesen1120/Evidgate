// Allowing issue creation follows the allowlisted consent URL (a foreign host never navigates);
// withdrawing asks once per opened dialog under one key, refreshes the connection list after the
// server erases write access, and drops everything on a project switch or destroy.
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import type { TrackerConnectionDto } from '../../core/data/tracker-data.service';
import { TrackerDataService, type TrackerProviderId } from '../../core/data/tracker-data.service';
import { ApiRequestError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { TrackerConnectionsStore, TRACKER_NAVIGATE } from './tracker-connections.store';
import { TrackerWriteStore } from './tracker-write.store';

function connection(
  provider: TrackerProviderId,
  state: TrackerConnectionDto['state'],
  createIssue: boolean,
): TrackerConnectionDto {
  return {
    id: 'c-' + provider,
    provider,
    state,
    capabilities: { create_issue: createIssue },
    granted_scopes: [],
    created_at: '2026-12-01T00:00:00Z',
  };
}

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

function refusal(
  kind: ApiRequestError['error']['kind'],
  code: string,
  retryAfterSeconds: number | null = null,
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status: kind === 'rate_limited' ? 429 : kind === 'forbidden' ? 403 : 409,
    code,
    message: 'm',
    requestId: 'r',
    retryable: true,
    details: [],
    retryAfterSeconds,
  });
}

function setup(initial: readonly TrackerConnectionDto[] = [connection('linear', 'active', true)]) {
  const project = signal<{ id: string } | null>({ id: 'p1' });
  const cardsList = signal(initial);
  const granted = new Set(['project:write', 'project:read']);
  const wide = signal(true);
  const navigate = vi.fn<(url: string) => void>();
  const refresh = vi.fn();
  const authorizeWrite = vi.fn<TrackerDataService['authorizeWrite']>();
  const withdrawWrite = vi.fn<TrackerDataService['withdrawWrite']>();
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      TrackerWriteStore,
      {
        provide: TrackerDataService,
        useValue: { authorizeWrite, withdrawWrite },
      },
      {
        provide: TrackerConnectionsStore,
        useValue: {
          cards: () => cardsList().map((item) => ({ provider: item.provider, connection: item })),
          refresh,
        },
      },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.has(code),
          currentProject: project,
          currentOrg: signal({ id: 'o1' }),
          onSessionEnd: () => () => undefined,
        },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          allowsMutation: () => wide(),
          canMutate: computed(() => wide()),
          narrow: computed(() => !wide()),
        },
      },
      { provide: TRACKER_NAVIGATE, useValue: navigate },
    ],
  });
  return {
    store: TestBed.inject(TrackerWriteStore),
    project,
    granted,
    wide,
    navigate,
    refresh,
    authorizeWrite,
    withdrawWrite,
    cardsList,
  };
}

describe('TrackerWriteStore', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('allow starts the write consent for the active connection and follows the URL', async () => {
    const { store, authorizeWrite, navigate } = setup();
    authorizeWrite.mockResolvedValueOnce({
      authorizationUrl: 'https://linear.app/a',
      expiresAt: '',
    });
    await store.allow('linear');
    expect(authorizeWrite).toHaveBeenCalledWith(
      'p1',
      'c-linear',
      'linear',
      expect.any(AbortSignal),
    );
    expect(navigate).toHaveBeenCalledWith('https://linear.app/a');
    expect(store.states().linear.failure).toBeNull();
    // Busy while the browser leaves: a second press starts no second consent.
    await store.allow('linear');
    expect(authorizeWrite).toHaveBeenCalledTimes(1);
  });

  it('never navigates when the consent URL failed the allowlist', async () => {
    const { store, authorizeWrite, navigate } = setup();
    authorizeWrite.mockResolvedValueOnce({ authorizationUrl: null, expiresAt: '' });
    await store.allow('linear');
    expect(navigate).not.toHaveBeenCalled();
    expect(store.states().linear.failure).toEqual({ kind: 'failed' });
  });

  it('classifies an allow refusal and gates a throttled retry behind Retry-After', async () => {
    vi.useFakeTimers();
    const { store, authorizeWrite, navigate } = setup();
    authorizeWrite.mockRejectedValueOnce(refusal('rate_limited', 'rate_limited', 30));
    await store.allow('linear');
    expect(store.states().linear.failure).toEqual({ kind: 'throttled', retryAfterSeconds: 30 });
    expect(store.states().linear.retryReady).toBe(false);
    await store.retry('linear');
    expect(authorizeWrite).toHaveBeenCalledTimes(1);

    vi.advanceTimersByTime(30_000);
    expect(store.states().linear.retryReady).toBe(true);
    authorizeWrite.mockRejectedValueOnce(refusal('conflict', 'tracker_reauth_required'));
    await store.retry('linear');
    expect(authorizeWrite).toHaveBeenCalledTimes(2);
    expect(store.states().linear.failure).toEqual({ kind: 'reauth_required' });
    expect(navigate).not.toHaveBeenCalled();
  });

  it('aborts a pending allow on project switch and never navigates when the project returns', async () => {
    const { store, authorizeWrite, navigate, project } = setup();
    TestBed.tick();
    const pending = deferred<{ authorizationUrl: string | null; expiresAt: string }>();
    authorizeWrite.mockReturnValueOnce(pending.promise);
    const allowing = store.allow('linear');
    const signal = authorizeWrite.mock.calls[0]?.[3];
    expect(signal?.aborted).toBe(false);

    project.set({ id: 'p2' });
    TestBed.tick();
    expect(signal?.aborted).toBe(true);
    expect(store.states().linear.busy).toBe(false);

    project.set({ id: 'p1' });
    TestBed.tick();
    pending.resolve({ authorizationUrl: 'https://linear.app/a', expiresAt: '' });
    await allowing;
    expect(navigate).not.toHaveBeenCalled();
  });

  it('opens the withdraw dialog under one key, and reopening after close mints another', async () => {
    const { store, withdrawWrite } = setup();
    store.openWithdraw('linear');
    expect(store.withdrawTarget()).toEqual({
      projectId: 'p1',
      provider: 'linear',
      connectionId: 'c-linear',
    });
    const pending = deferred<void>();
    withdrawWrite.mockReturnValueOnce(pending.promise);
    const first = store.confirmWithdraw();
    void store.confirmWithdraw();
    expect(withdrawWrite).toHaveBeenCalledTimes(1);
    const key = withdrawWrite.mock.calls[0]?.[2];
    expect(key).toBeTruthy();
    pending.resolve();
    expect(await first).toBe(true);
    expect(store.announcement()).toEqual({ provider: 'linear', kind: 'withdrawn' });
    // The key is spent: the dialog that is still closing cannot send again.
    expect(await store.confirmWithdraw()).toBe(false);
    expect(withdrawWrite).toHaveBeenCalledTimes(1);
    expect(withdrawWrite.mock.calls[0]?.[0]).toBe('p1');
    expect(withdrawWrite.mock.calls[0]?.[1]).toBe('c-linear');

    store.openWithdraw('linear');
    store.closeWithdraw();
    store.openWithdraw('linear');
    const second = deferred<void>();
    withdrawWrite.mockReturnValueOnce(second.promise);
    const again = store.confirmWithdraw();
    expect(withdrawWrite.mock.calls[1]?.[2]).not.toBe(key);
    second.resolve();
    await again;
  });

  it('refreshes the connection list after a withdraw and announces it', async () => {
    const { store, withdrawWrite, refresh } = setup();
    withdrawWrite.mockResolvedValueOnce();
    store.openWithdraw('linear');
    expect(await store.confirmWithdraw()).toBe(true);
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(store.announcement()).toEqual({ provider: 'linear', kind: 'withdrawn' });
  });

  it('says the connection changed, not that it was withdrawn, after a conflict', async () => {
    const { store, withdrawWrite, refresh } = setup();
    withdrawWrite.mockRejectedValueOnce(refusal('conflict', 'tracker_reauth_required'));
    store.openWithdraw('linear');
    expect(await store.confirmWithdraw()).toBe(true);
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(store.announcement()).toEqual({ provider: 'linear', kind: 'changed' });
  });

  it('gates a throttled withdraw behind Retry-After and keeps the dialog key', async () => {
    vi.useFakeTimers();
    const { store, withdrawWrite } = setup();
    withdrawWrite
      .mockRejectedValueOnce(refusal('rate_limited', 'rate_limited', 15))
      .mockResolvedValueOnce();
    store.openWithdraw('linear');
    expect(await store.confirmWithdraw()).toBe(false);
    expect(store.withdrawFailure()).toEqual({ kind: 'throttled', retryAfterSeconds: 15 });
    expect(store.withdrawRetryReady()).toBe(false);
    expect(await store.confirmWithdraw()).toBe(false);
    expect(withdrawWrite).toHaveBeenCalledTimes(1);

    vi.advanceTimersByTime(15_000);
    expect(store.withdrawRetryReady()).toBe(true);
    expect(await store.confirmWithdraw()).toBe(true);
    expect(withdrawWrite).toHaveBeenCalledTimes(2);
    expect(withdrawWrite.mock.calls[1]?.[2]).toBe(withdrawWrite.mock.calls[0]?.[2]);
  });

  it('does not open withdraw for a connection without write consent or without the right', () => {
    const { store, granted } = setup([
      connection('linear', 'active', false),
      connection('jira_cloud', 'active', true),
    ]);
    store.openWithdraw('linear');
    expect(store.withdrawTarget()).toBeNull();
    granted.delete('project:write');
    store.openWithdraw('jira_cloud');
    expect(store.withdrawTarget()).toBeNull();
  });
});
