import { inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { CaseDto } from '@evidgate/sdk';

import { CaseListDataService } from '../../../core/data/case-list-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';

const PICKER_PAGE_SIZE = 50;

/** The cases loaded so far; `listCases` has no text search, so filtering happens over these. */
export const CasePickerStore = signalStore(
  withState({
    projectId: '',
    cases: [] as readonly CaseDto[],
    nextCursor: null as string | null,
    /** True until the first page answers. */
    loading: true,
    loadingMore: false,
    error: null as ApiError | null,
    suggested: null as CaseDto | null,
    suggestedMissing: false,
  }),
  withProps(() => ({ data: inject(CaseListDataService), abort: new AbortController() })),
  withMethods((store) => {
    async function load(cursor: string | null): Promise<void> {
      patchState(store, { loading: cursor === null, loadingMore: cursor !== null, error: null });
      try {
        const page = await store.data.list(
          store.projectId(),
          cursor === null ? { limit: PICKER_PAGE_SIZE } : { limit: PICKER_PAGE_SIZE, cursor },
          store.abort.signal,
        );
        patchState(store, {
          cases: cursor === null ? page.items : [...store.cases(), ...page.items],
          nextCursor: page.next_cursor,
          loading: false,
          loadingMore: false,
        });
      } catch (cause) {
        if (!isApiRequestError(cause)) return;
        patchState(store, { error: cause.error, loading: false, loadingMore: false });
      }
    }
    return {
      start(projectId: string): void {
        patchState(store, {
          projectId,
          cases: [],
          nextCursor: null,
          suggested: null,
          suggestedMissing: false,
        });
        void load(null);
      },
      /** Also the retry: the failed read is the first page, or the one after the last loaded. */
      loadMore(): Promise<void> {
        if (store.loading() || store.loadingMore()) return Promise.resolve();
        return load(store.cases().length === 0 ? null : store.nextCursor());
      },
      /** The proposed case may sit on a page not loaded yet, so it is read by id. */
      async suggest(caseId: string): Promise<CaseDto | null> {
        try {
          const { row } = await store.data.get(caseId, store.abort.signal);
          if (store.abort.signal.aborted) return null;
          const usable = row.project_id === store.projectId() && row.status !== 'archived';
          patchState(store, { suggested: usable ? row : null, suggestedMissing: !usable });
          return usable ? row : null;
        } catch {
          if (!store.abort.signal.aborted) patchState(store, { suggestedMissing: true });
          return null;
        }
      },
    };
  }),
  withHooks({
    onDestroy(store) {
      store.abort.abort();
    },
  }),
);
