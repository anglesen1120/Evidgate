// One server page of a report list plus the opaque cursors that led to it; the history of
// reports and the share links of one report walk their pages the same way.

import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStoreFeature,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { takeKeysetPage, type KeysetRefusals, type KeysetStep } from '../../../shared/keyset-walk';

const PAGE_SIZES: readonly number[] = [20, 50, 100];

interface ReportPageState<Row> {
  rows: readonly Row[];
  phase: 'idle' | 'loading' | 'ready' | 'error';
  page: number;
  pageSize: number;
  nextCursor: string | null;
  loading: boolean;
  error: ApiError | null;
}

function initialState<Row>(): ReportPageState<Row> {
  return {
    rows: [],
    phase: 'idle',
    page: 1,
    pageSize: 20,
    nextCursor: null,
    loading: false,
    error: null,
  };
}

export type ReadReportPage<Row> = (
  query: { limit: number; cursor?: string },
  signal: AbortSignal,
) => Promise<{ items: Row[]; next_cursor: string | null }>;

/** What a walk is about; `key` decides whether it has to start over. */
export interface ReportPageSubject<Row> {
  readonly key: string;
  readonly read: ReadReportPage<Row>;
}

export interface ReportPageCopy {
  readonly stalled: string;
  readonly unresolved: string;
}

interface PageTarget {
  readonly page: number;
  readonly cursor: string | null;
  readonly size: number;
}

/** Bookkeeping of the walk that no template reads. */
interface ReadTrail<Row> {
  key: string | null;
  read: ReadReportPage<Row> | null;
  visited: readonly (string | null)[];
  failed: PageTarget | null;
  active: AbortController | null;
}

function emptyTrail<Row>(): ReadTrail<Row> {
  return { key: null, read: null, visited: [null], failed: null, active: null };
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

async function fetchPage<Row>(
  read: ReadReportPage<Row>,
  keyOf: (row: Row) => string,
  refusals: KeysetRefusals,
  { cursor, size }: PageTarget,
  visited: readonly (string | null)[],
  signal: AbortSignal,
): Promise<KeysetStep<Row, string>> {
  const query = cursor === null ? { limit: size } : { limit: size, cursor };
  const response = await read(query, signal);
  const next = response.next_cursor;
  return takeKeysetPage({
    cursor,
    items: response.items,
    // A cursor already walked would loop; report it as the repeated one.
    nextCursor: next !== null && visited.includes(next) ? cursor : next,
    seen: new Set<string>(),
    keyOf,
    refusals,
  });
}

/** A lost permission or subject drops the rows; any other failure keeps the page on screen. */
function failedState<Row>(error: ApiError, hadPage: boolean): Partial<ReportPageState<Row>> {
  if (error.kind === 'forbidden' || error.kind === 'not_found') {
    return { rows: [], nextCursor: null, phase: 'error', loading: false, error };
  }
  return { phase: hadPage ? 'ready' : 'error', loading: false, error };
}

export function withReportPages<Row>(keyOf: (row: Row) => string, copy: ReportPageCopy) {
  const stalled = localFailure('cursor_repeated', copy.stalled);
  const refusals: KeysetRefusals = { cursorRepeated: stalled, pageWithoutNewRows: stalled };
  const thrown = (error: unknown): KeysetStep<Row, string> => ({
    outcome: 'refused',
    error: isApiRequestError(error)
      ? error.error
      : localFailure('request_unresolved', copy.unresolved),
  });
  return signalStoreFeature(
    withState<ReportPageState<Row>>(initialState<Row>()),
    withProps(() => ({
      _session: inject(SessionStore),
      _wait: createRetryAfterWait(),
      _trail: emptyTrail<Row>(),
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
        Object.assign(store._trail, emptyTrail<Row>());
        store._wait.clear();
        patchState(store, initialState<Row>());
      },
      async _read(target: PageTarget): Promise<void> {
        const trail = store._trail;
        if (trail.read === null) return;
        trail.active?.abort();
        const current = (trail.active = new AbortController());
        const visited = [...trail.visited.slice(0, target.page - 1), target.cursor];
        store._wait.clear();
        const phase = store.phase() === 'ready' ? 'ready' : 'loading';
        patchState(store, { phase, loading: true, error: null });
        const step = await fetchPage(
          trail.read,
          keyOf,
          refusals,
          target,
          visited,
          current.signal,
        ).catch(thrown);
        if (current.signal.aborted) return;
        if (step.outcome === 'refused') {
          trail.failed = target;
          store._wait.start(step.error.retryAfterSeconds);
          patchState(store, failedState<Row>(step.error, phase === 'ready'));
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
      const current = (): PageTarget => ({
        page: store.page(),
        cursor: store._trail.visited[store.page() - 1] ?? null,
        size: store.pageSize(),
      });
      return {
        /** Starts the walk over for another subject; `null` only drops what is shown. */
        async openPages(subject: ReportPageSubject<Row> | null): Promise<void> {
          if ((subject?.key ?? null) === store._trail.key) return;
          store.clear();
          if (subject === null) return;
          store._trail.key = subject.key;
          store._trail.read = subject.read;
          await store._read(first());
        },
        /** After a write: reads page one again, even over a read that is still in flight. */
        async reload(): Promise<void> {
          await store._read(first());
        },
        /** After a write: reads the page on screen again. */
        async reloadCurrent(): Promise<void> {
          await store._read(current());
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
}
