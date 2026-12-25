import { computed, inject } from '@angular/core';
import { patchState, signalStore, withComputed, withMethods, withState } from '@ngrx/signals';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import type { ListPlace } from './release-list-place';
import { rowOfSummary, type ReleaseRow } from './release-model';

/** Default page size of the release list; the server also defaults to 50, so every read names it. */
export const RELEASE_LIST_PAGE_SIZE = 20;

/** The page sizes the list pager may choose; anything else is ignored. */
export const RELEASE_LIST_PAGE_SIZES: readonly number[] = [20, 50, 100];

export type ReleaseListStatus = 'idle' | 'loading' | 'ready' | 'error';

interface ReleaseListState {
  projectId: string | null;
  rows: readonly ReleaseRow[];
  status: ReleaseListStatus;
  loadError: ApiError | null;
  pagingError: ApiError | null;
  busy: boolean;
  page: number;
  pageSize: number;
  /** Cursors of every page read so far, index = page - 1; lets `previous` go back exactly. */
  cursors: readonly (string | null)[];
  nextCursor: string | null;
}

const NO_ROWS: readonly ReleaseRow[] = [];

/** A rejection that is not the server's answer: no response exists, so nothing is taken from it. */
const UNRESOLVED_FAILURE: ApiError = {
  kind: 'unexpected',
  status: 0,
  code: 'request_unresolved',
  message: 'The request did not complete, so nothing was confirmed. Try again.',
  requestId: null,
  retryable: true,
  details: [],
  retryAfterSeconds: null,
};

const INITIAL_STATE: ReleaseListState = {
  projectId: null,
  rows: NO_ROWS,
  status: 'idle',
  loadError: null,
  pagingError: null,
  busy: false,
  page: 1,
  pageSize: RELEASE_LIST_PAGE_SIZE,
  cursors: [null],
  nextCursor: null,
};

export const ReleaseListStore = signalStore(
  withState<ReleaseListState>(INITIAL_STATE),
  withComputed(({ nextCursor, page }) => ({
    hasNext: computed(() => nextCursor() !== null),
    hasPrevious: computed(() => page() > 1),
  })),
  withMethods((store) => {
    const data = inject(ReleasesDataService);
    let newestRead = 0;
    let failed: { page: number; cursor: string | null } | null = null;

    async function read(page: number, cursor: string | null): Promise<void> {
      const projectId = store.projectId();
      if (projectId === null || store.busy()) return;
      const sequence = ++newestRead;
      const first = store.status() !== 'ready';
      failed = null;
      patchState(store, { busy: true, loadError: null, pagingError: null });
      try {
        const answer = await data.list(projectId, {
          limit: store.pageSize(),
          ...(cursor === null ? {} : { cursor }),
        });
        if (sequence !== newestRead) return;
        const cursors = [...store.cursors().slice(0, page - 1), cursor];
        patchState(store, {
          rows: answer.items.map(rowOfSummary),
          nextCursor: answer.next_cursor,
          cursors,
          page,
          status: 'ready',
          busy: false,
        });
      } catch (error: unknown) {
        if (sequence !== newestRead) return;
        const failure = isApiRequestError(error) ? error.error : UNRESOLVED_FAILURE;
        failed = { page, cursor };
        patchState(
          store,
          first
            ? { status: 'error', loadError: failure, rows: NO_ROWS, busy: false }
            : { pagingError: failure, busy: false },
        );
      }
    }

    return {
      /** Start (or restart) the list of `projectId`; a previous project's answer is dropped. */
      async init(projectId: string, resume: ListPlace | null = null): Promise<void> {
        newestRead += 1;
        const place = resume ?? INITIAL_STATE;
        patchState(store, {
          ...INITIAL_STATE,
          projectId,
          status: 'loading',
          pageSize: place.pageSize,
          cursors: place.cursors,
        });
        await read(place.page, place.cursors[place.page - 1] ?? null);
      },
      /** Change the page size and restart at page 1; the previous cursor history is dropped. */
      async setPageSize(size: number): Promise<void> {
        if (
          !RELEASE_LIST_PAGE_SIZES.includes(size) ||
          (size === store.pageSize() && store.page() === 1)
        )
          return;
        newestRead += 1;
        patchState(store, {
          pageSize: size,
          page: 1,
          cursors: [null],
          nextCursor: null,
          status: 'loading',
        });
        await read(1, null);
      },
      async next(): Promise<void> {
        if (store.status() !== 'ready' || !store.hasNext()) return;
        await read(store.page() + 1, store.nextCursor());
      },
      async previous(): Promise<void> {
        if (store.status() !== 'ready' || !store.hasPrevious()) return;
        await read(store.page() - 1, store.cursors()[store.page() - 2] ?? null);
      },
      /** Retry whichever read last failed: the first load, or the page the user asked for. */
      async retry(): Promise<void> {
        if (failed !== null) await read(failed.page, failed.cursor);
      },
    };
  }),
);
