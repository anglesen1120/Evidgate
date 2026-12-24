// Availability: only with tracker:create_issue, and only an active connection holding the
// create-issue capability may file. A 429 wait gates the retry; a project switch drops a late list.
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import type { TrackerConnectionDto } from '../../core/data/tracker-data.service';
import { TrackerDataService } from '../../core/data/tracker-data.service';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { FilingAvailabilityStore, filingConnections } from './filing-availability.store';

function connection(
  id: string,
  provider: TrackerConnectionDto['provider'],
  state: TrackerConnectionDto['state'],
  createIssue: boolean,
): TrackerConnectionDto {
  return {
    id,
    provider,
    state,
    capabilities: { create_issue: createIssue },
    granted_scopes: [],
    created_at: '2026-12-01T00:00:00Z',
  };
}

function failure(kind: ApiError['kind'], retryAfterSeconds: number | null = null): ApiRequestError {
  return new ApiRequestError({
    kind,
    status: kind === 'rate_limited' ? 429 : 500,
    code: 'x',
    message: 'm',
    requestId: 'r',
    retryable: true,
    details: [],
    retryAfterSeconds,
  });
}

function setup(options: { permissions?: readonly string[]; project?: string } = {}) {
  const granted = new Set(options.permissions ?? ['tracker:create_issue', 'project:read']);
  const project = signal<{ id: string } | null>({ id: options.project ?? 'p1' });
  const list = vi.fn<TrackerDataService['listConnections']>();
  let endSession: () => void = () => undefined;
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      FilingAvailabilityStore,
      { provide: TrackerDataService, useValue: { listConnections: list } },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.has(code),
          currentProject: project,
          currentOrg: signal({ id: 'o1' }),
          onSessionEnd: (callback: () => void) => {
            endSession = callback;
            return () => undefined;
          },
        },
      },
    ],
  });
  return {
    store: TestBed.inject(FilingAvailabilityStore),
    list,
    project,
    endSession: () => endSession(),
  };
}

describe('FilingAvailabilityStore', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('keeps only active connections holding the create-issue capability', () => {
    const items = [
      connection('a', 'jira_cloud', 'active', true),
      connection('b', 'linear', 'active', false),
      connection('c', 'linear', 'needs_reauth', true),
      connection('d', 'linear', 'disconnected', true),
    ];
    expect(filingConnections(items)).toEqual([{ id: 'a', provider: 'jira_cloud' }]);
  });

  it('is permitted only with tracker:create_issue and opens trackers only with project:read', () => {
    const { store } = setup({ permissions: ['project:read'] });
    expect(store.permitted()).toBe(false);
    expect(store.canOpenTrackers()).toBe(true);
    expect(store.status()).toBe('loading');
    store.reload();
    expect(store.status()).toBe('ready');
    expect(store.connections()).toEqual([]);
  });

  it('shows the action to a member with tracker:create_issue but no tracker page link without project:read', () => {
    const { store } = setup({ permissions: ['tracker:create_issue'] });
    expect(store.permitted()).toBe(true);
    expect(store.canOpenTrackers()).toBe(false);
  });

  it('loads the filing connections and answers ready', async () => {
    const { store, list } = setup();
    list.mockResolvedValue({
      items: [
        connection('a', 'jira_cloud', 'active', true),
        connection('b', 'linear', 'active', false),
      ],
    });
    store.reload();
    await vi.waitFor(() => expect(store.status()).toBe('ready'));
    expect(store.connections()).toEqual([{ id: 'a', provider: 'jira_cloud' }]);
  });

  it('gates a throttled retry behind Retry-After', async () => {
    vi.useFakeTimers();
    try {
      const { store, list } = setup();
      list.mockRejectedValueOnce(failure('rate_limited', 30));
      store.reload();
      await vi.waitFor(() => expect(store.status()).toBe('error'));
      expect(store.retryReady()).toBe(false);
      store.retry();
      expect(list).toHaveBeenCalledTimes(1);
      vi.advanceTimersByTime(31_000);
      expect(store.retryReady()).toBe(true);
      list.mockResolvedValueOnce({ items: [] });
      store.retry();
      expect(list).toHaveBeenCalledTimes(2);
    } finally {
      vi.useRealTimers();
    }
  });

  it('drops a late list answer after the project changed before it landed', async () => {
    const { store, list, project } = setup();
    let resolveList: (value: { items: TrackerConnectionDto[] }) => void = () => undefined;
    list.mockResolvedValue({ items: [] });
    list.mockReturnValueOnce(
      new Promise((done) => {
        resolveList = done;
      }),
    );
    TestBed.tick();
    store.reload();
    project.set({ id: 'p2' });
    TestBed.tick();
    resolveList({ items: [connection('a', 'jira_cloud', 'active', true)] });
    await Promise.resolve();
    await Promise.resolve();
    expect(store.connections()).toEqual([]);
  });

  it('clears its state when the session ends', async () => {
    const { store, list, endSession } = setup();
    list.mockResolvedValue({ items: [connection('a', 'jira_cloud', 'active', true)] });
    store.reload();
    await vi.waitFor(() => expect(store.connections()).toHaveLength(1));
    endSession();
    expect(store.connections()).toEqual([]);
  });
});
