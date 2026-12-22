// One server page of published reports plus the opaque cursors that led to it.

import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { TestReportSummaryDto } from '@evidgate/sdk';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { takeKeysetPage, type KeysetStep } from '../../../shared/keyset-walk';
import { REPORT_HISTORY_COPY } from './report-history.copy';

const PAGE_SIZES: readonly number[] = [20, 50, 100];

interface ReportHistoryState {
  rows: readonly TestReportSummaryDto[];
  phase: 'idle' | 'loading' | 'ready' | 'error';
  page: number;
  pageSize: number;
  nextCursor: string | null;
  loading: boolean;
  error: ApiError | null;
}

const INITIAL: ReportHistoryState = {
  rows: [],
  phase: 'idle',
  page: 1,
  pageSize: 20,
  nextCursor: null,
  loading: false,
  error: null,
};

interface PageTarget {
  readonly page: number;
  readonly cursor: string | null;
  readonly size: number;
}

type ReportStep = KeysetStep<TestReportSummaryDto, string>;

/** Bookkeeping of the walk that no template reads. */
interface ReadTrail {
  projectId: string | null;
  visited: readonly (string | null)[];
  failed: PageTarget | null;
  active: AbortController | null;
}

function emptyTrail(): ReadTrail {
  return { projectId: null, visited: [null], failed: null, active: null };
}

function localFailure(code: string, message: string): ApiError {
  return {
    kind: 'unexpected',
    status: 0,
    code,
    message,
    requestId: null,
    retryable: true,
    details: [],
    retryAfterSeconds: null,
  };
}

const STALLED = localFailure('cursor_repeated', REPORT_HISTORY_COPY.stalled);
const REFUSALS = { cursorRepeated: STALLED, pageWithoutNewRows: STALLED };

async function fetchPage(
  data: ReportsDataService,
  projectId: string,
  { cursor, size }: PageTarget,
  visited: readonly (string | null)[],
  signal: AbortSignal,
): Promise<ReportStep> {
  const query = cursor === null ? { limit: size } : { limit: size, cursor };
  const response = await data.listReports(projectId, query, signal);
  const next = response.next_cursor;
  return takeKeysetPage({
    cursor,
    items: response.items,
    // A cursor already walked would loop; report it as the repeated one.
    nextCursor: next !== null && visited.includes(next) ? cursor : next,
    seen: new Set<string>(),
    keyOf: (row) => row.report_id,
    refusals: REFUSALS,
  });
}

function thrownStep(error: unknown): ReportStep {
  return {
    outcome: 'refused',
    error: isApiRequestError(error)
      ? error.error
      : localFailure('request_unresolved', REPORT_HISTORY_COPY.unresolved),
  };
}

/** A lost permission or project drops the rows; any other failure keeps the page on screen. */
function failedState(error: ApiError, hadPage: boolean): Partial<ReportHistoryState> {
  if (error.kind === 'forbidden' || error.kind === 'not_found') {
    return { rows: [], nextCursor: null, phase: 'error', loading: false, error };
  }
  return { phase: hadPage ? 'ready' : 'error', loading: false, error };
}

export const ReportHistoryStore = signalStore(
  withState<ReportHistoryState>(INITIAL),
  withProps(() => ({
    _data: inject(ReportsDataService),
    _session: inject(SessionStore),
    _wait: createRetryAfterWait(),
    _trail: emptyTrail(),
  })),
  withComputed((store) => ({
    hasNext: computed(() => store.nextCursor() !== null),
    retryReady: computed(() => store._wait.ready()),
    loadError: computed(() => (store.phase() === 'error' ? store.error() : null)),
    pageError: computed(() => (store.phase() === 'ready' ? store.error() : null)),
  })),
  withMethods((store) => ({
    clear(): void {
      store._trail.active?.abort();
      Object.assign(store._trail, emptyTrail());
      store._wait.clear();
      patchState(store, INITIAL);
    },
    async _read(target: PageTarget): Promise<void> {
      const trail = store._trail;
      if (trail.projectId === null) return;
      trail.active?.abort();
      const current = (trail.active = new AbortController());
      const visited = [...trail.visited.slice(0, target.page - 1), target.cursor];
      store._wait.clear();
      const phase = store.phase() === 'ready' ? 'ready' : 'loading';
      patchState(store, { phase, loading: true, error: null });
      const step = await fetchPage(
        store._data,
        trail.projectId,
        target,
        visited,
        current.signal,
      ).catch(thrownStep);
      if (current.signal.aborted) return;
      if (step.outcome === 'refused') {
        trail.failed = target;
        store._wait.start(step.error.retryAfterSeconds);
        patchState(store, failedState(step.error, phase === 'ready'));
        return;
      }
      trail.failed = null;
      trail.visited = visited;
      patchState(store, {
        rows: step.fresh,
        nextCursor: step.nextCursor,
        page: target.page,
        pageSize: target.size,
        phase: 'ready',
        loading: false,
      });
    },
  })),
  withMethods((store) => {
    const idle = (): boolean => !store.loading() && store._wait.ready();
    const first = (size = store.pageSize()): PageTarget => ({ page: 1, cursor: null, size });
    return {
      async open(project: string | null): Promise<void> {
        if (project === store._trail.projectId) return;
        store.clear();
        store._trail.projectId = project;
        await store._read(first());
      },
      async refresh(): Promise<void> {
        if (idle()) await store._read(first());
      },
      async next(): Promise<void> {
        const cursor = store.nextCursor();
        if (idle() && cursor !== null)
          await store._read({ page: store.page() + 1, cursor, size: store.pageSize() });
      },
      async previous(): Promise<void> {
        const page = store.page() - 1;
        const cursor = store._trail.visited[page - 1] ?? null;
        if (idle() && page >= 1) await store._read({ page, cursor, size: store.pageSize() });
      },
      async setPageSize(size: number): Promise<void> {
        if (idle() && PAGE_SIZES.includes(size) && size !== store.pageSize())
          await store._read(first(size));
      },
      async retry(): Promise<void> {
        if (idle() && store._trail.failed) await store._read(store._trail.failed);
      },
    };
  }),
  withHooks((store) => {
    let unregister: (() => void) | undefined;
    return {
      onInit: () => {
        unregister = store._session.onSessionEnd(() => store.clear());
      },
      onDestroy: () => {
        unregister?.();
        store.clear();
      },
    };
  }),
);
