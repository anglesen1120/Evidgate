// The generated-scripts list: one page of the served list, the filters that select it, the cursor
// history that lets the pager go back, and the project's testability score shown beside it.
//
// Reads are sequenced and abortable: a filter change supersedes an answer still in flight, and a
// page read that fails keeps the rows already on screen while naming its refusal.
import { computed, inject } from '@angular/core';
import { patchState, signalStore, withComputed, withMethods, withState } from '@ngrx/signals';
import type { ProjectTestabilityDto, ScriptRevisionState } from '@evidgate/sdk';

import { GeneratedScriptsDataService } from '../../../core/data/generated-scripts-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import type { ScriptListFilters } from './script-model';
import {
  NO_FILTERS,
  SCRIPT_LIST_PAGE_SIZE,
  SCRIPT_LIST_PAGE_SIZES,
  sameFilters,
  type ScriptListItem,
  type ScriptListPlace,
} from './script-model';

export type ScriptListStatus = 'idle' | 'loading' | 'ready' | 'error';
export type TestabilityStatus = 'loading' | 'ready' | 'error';

interface ScriptListState {
  projectId: string | null;
  status: ScriptListStatus;
  rows: readonly ScriptListItem[];
  filters: ScriptListFilters;
  pageSize: number;
  page: number;
  cursors: readonly (string | null)[];
  nextCursor: string | null;
  loadError: ApiError | null;
  pagingError: ApiError | null;
  repeatedCursor: boolean;
  testability: ProjectTestabilityDto | null;
  testabilityStatus: TestabilityStatus;
  testabilityError: ApiError | null;
}

const NO_ROWS: readonly ScriptListItem[] = [];

const INITIAL_STATE: ScriptListState = {
  projectId: null,
  status: 'idle',
  rows: NO_ROWS,
  filters: NO_FILTERS,
  pageSize: SCRIPT_LIST_PAGE_SIZE,
  page: 1,
  cursors: [null],
  nextCursor: null,
  loadError: null,
  pagingError: null,
  repeatedCursor: false,
  testability: null,
  testabilityStatus: 'loading',
  testabilityError: null,
};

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

function failureOf(error: unknown): ApiError {
  return isApiRequestError(error) ? error.error : UNRESOLVED_FAILURE;
}

type ReadMode = 'load' | 'page' | 'refresh';

interface FailedRead {
  readonly page: number;
  readonly cursor: string | null;
  readonly mode: ReadMode;
}

export const ScriptListStore = signalStore(
  withState<ScriptListState>(INITIAL_STATE),
  withComputed(({ status, rows, filters, nextCursor, page, repeatedCursor }) => ({
    filtered: computed(
      () =>
        filters().state !== null || filters().caseId !== null || filters().revisionState !== null,
    ),
    empty: computed(() => status() === 'ready' && rows().length === 0),
    hasNext: computed(() => nextCursor() !== null && !repeatedCursor()),
    hasPrevious: computed(() => page() > 1),
  })),
  withMethods((store) => {
    const data = inject(GeneratedScriptsDataService);
    let newestRead = 0;
    let newestTestability = 0;
    let listController: AbortController | null = null;
    let testabilityController: AbortController | null = null;
    let failed: FailedRead | null = null;

    function abortList(): void {
      listController?.abort();
      listController = null;
    }

    function abortTestability(): void {
      testabilityController?.abort();
      testabilityController = null;
    }

    async function read(page: number, cursor: string | null, mode: ReadMode): Promise<void> {
      const projectId = store.projectId();
      if (projectId === null) return;
      abortList();
      const controller = new AbortController();
      listController = controller;
      const sequence = ++newestRead;
      failed = null;
      const current = (): boolean =>
        sequence === newestRead && !controller.signal.aborted && store.projectId() === projectId;
      patchState(store, { loadError: null, pagingError: null });
      try {
        const answer = await data.list(projectId, queryOf(cursor), controller.signal);
        if (!current()) return;
        const cursors = [...store.cursors().slice(0, page - 1), cursor];
        const next = answer.next_cursor ?? null;
        const repeated = next !== null && cursors.includes(next);
        patchState(store, {
          rows: answer.items,
          nextCursor: next,
          repeatedCursor: repeated,
          cursors,
          page,
          status: 'ready',
        });
      } catch (error: unknown) {
        if (!current()) return;
        const failure = failureOf(error);
        failed = { page, cursor, mode };
        patchState(
          store,
          mode === 'load'
            ? { status: 'error', loadError: failure, rows: NO_ROWS }
            : { pagingError: failure },
        );
      } finally {
        if (listController === controller) listController = null;
      }
    }

    function queryOf(cursor: string | null): {
      limit: number;
      state?: ScriptListItem['state'];
      case?: string;
      revision_state?: ScriptRevisionState;
      cursor?: string;
    } {
      const filters = store.filters();
      return {
        limit: store.pageSize(),
        ...(cursor === null ? {} : { cursor }),
        ...(filters.state === null ? {} : { state: filters.state }),
        ...(filters.caseId === null ? {} : { case: filters.caseId }),
        ...(filters.revisionState === null ? {} : { revision_state: filters.revisionState }),
      };
    }

    async function readTestability(projectId: string): Promise<void> {
      abortTestability();
      const controller = new AbortController();
      testabilityController = controller;
      const sequence = ++newestTestability;
      patchState(store, { testabilityStatus: 'loading', testabilityError: null });
      try {
        const answer = await data.testability(projectId, controller.signal);
        if (sequence !== newestTestability || store.projectId() !== projectId) return;
        patchState(store, { testability: answer, testabilityStatus: 'ready' });
      } catch (error: unknown) {
        if (sequence !== newestTestability || store.projectId() !== projectId) return;
        patchState(store, {
          testability: null,
          testabilityStatus: 'error',
          testabilityError: failureOf(error),
        });
      } finally {
        if (testabilityController === controller) testabilityController = null;
      }
    }

    return {
      /** Opens the list for `projectId`: a new filter set starts at page 1, else resume `place`. */
      async open(
        projectId: string,
        filters: ScriptListFilters,
        place: ScriptListPlace | null = null,
      ): Promise<void> {
        const changedProject = store.projectId() !== projectId;
        const sameList = !changedProject && sameFilters(filters, store.filters());
        const usablePlace =
          place !== null &&
          place.projectId === projectId &&
          (SCRIPT_LIST_PAGE_SIZES as readonly number[]).includes(place.pageSize) &&
          place.page >= 1 &&
          place.cursors.length >= place.page;
        const page = usablePlace ? place.page : sameList ? store.page() : 1;
        const pageSize = usablePlace ? place.pageSize : store.pageSize();
        const cursors = usablePlace ? place.cursors : sameList ? store.cursors() : [null];
        newestRead += 1;
        patchState(store, {
          projectId,
          filters,
          status: sameList && store.rows().length > 0 ? store.status() : 'loading',
          rows: sameList ? store.rows() : NO_ROWS,
          pageSize,
          page,
          cursors,
          nextCursor: null,
          repeatedCursor: false,
          loadError: null,
          pagingError: null,
          ...(changedProject
            ? {
                testability: null,
                testabilityStatus: 'loading' as const,
                testabilityError: null,
              }
            : {}),
        });
        await Promise.all([
          read(page, cursors[page - 1] ?? null, 'load'),
          changedProject || store.testabilityStatus() !== 'ready'
            ? readTestability(projectId)
            : Promise.resolve(),
        ]);
      },
      async setPageSize(size: number): Promise<void> {
        if (!(SCRIPT_LIST_PAGE_SIZES as readonly number[]).includes(size)) return;
        if (size === store.pageSize() && store.page() === 1) return;
        patchState(store, {
          pageSize: size,
          page: 1,
          cursors: [null],
          nextCursor: null,
          repeatedCursor: false,
          status: 'loading',
          loadError: null,
          pagingError: null,
        });
        await read(1, null, 'load');
      },
      async next(): Promise<void> {
        const cursor = store.nextCursor();
        if (store.status() !== 'ready' || cursor === null || store.repeatedCursor()) return;
        await read(store.page() + 1, cursor, 'page');
      },
      async previous(): Promise<void> {
        if (store.status() !== 'ready' || !store.hasPrevious()) return;
        const page = store.page() - 1;
        await read(page, store.cursors()[page - 1] ?? null, 'page');
      },
      /** Re-reads the page on screen; the rows stay visible if the refresh fails. */
      async refresh(): Promise<void> {
        const page = store.page();
        // With no rows yet (the first read is running or failed) this read is the first load.
        const mode = store.status() === 'ready' ? 'refresh' : 'load';
        if (mode === 'load') patchState(store, { status: 'loading' });
        await read(page, store.cursors()[page - 1] ?? null, mode);
      },
      async retry(): Promise<void> {
        const target = failed;
        if (target !== null) await read(target.page, target.cursor, target.mode);
      },
      async reloadTestability(): Promise<void> {
        const projectId = store.projectId();
        if (projectId !== null) await readTestability(projectId);
      },
      place(): ScriptListPlace | null {
        const projectId = store.projectId();
        return projectId === null
          ? null
          : {
              projectId,
              page: store.page(),
              pageSize: store.pageSize(),
              cursors: store.cursors(),
            };
      },
      /** Called by the owning dialog/route when the list leaves the screen: no read may land later. */
      dispose(): void {
        newestRead += 1;
        newestTestability += 1;
        abortList();
        abortTestability();
      },
    };
  }),
);
