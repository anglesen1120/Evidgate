// The releases a manual run may take: keyset pages of one project's releases, read on demand.
// The server binds only an active release, so the picker offers only those and counts the drafts.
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
import type { ReleaseSummary } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { mapApiError } from '../../../core/http/error-mapper';
import { createRetryAfterWait } from '../../../core/http/retry';
import { takeKeysetPage } from '../../../shared/keyset-walk';

const PAGE_LIMIT = 100;

interface ReleaseOptionsState {
  readonly releases: readonly ReleaseSummary[];
  readonly status: 'loading' | 'ready' | 'error';
  readonly error: ApiError | null;
  readonly nextCursor: string | null;
  readonly loadingMore: boolean;
}

const EMPTY: ReleaseOptionsState = {
  releases: [],
  status: 'loading',
  error: null,
  nextCursor: null,
  loadingMore: false,
};

function stalled(): ApiError {
  return {
    ...mapApiError({ status: 0, body: null }),
    code: 'release_list_stalled',
    message: $localize`:@@authoring.manual-runs.release-picker.stalled:The release list did not advance. Reload it.`,
    retryable: true,
  };
}

export const ReleaseOptionsStore = signalStore(
  withState<ReleaseOptionsState>(EMPTY),
  withProps(() => ({
    data: inject(ReleasesDataService),
    wait: createRetryAfterWait(),
    /** A newer read supersedes the answer still on the way. */
    reads: { sequence: 0, projectId: null as string | null, seen: new Set<string>() },
  })),
  withComputed((store) => ({
    active: computed(() => store.releases().filter((release) => release.state === 'active')),
    drafts: computed(() => store.releases().filter((release) => release.state === 'draft').length),
    retryReady: computed(() => store.wait.ready()),
  })),
  withMethods((store) => {
    async function read(cursor: string | null): Promise<void> {
      const projectId = store.reads.projectId;
      if (projectId === null) return;
      const sequence = ++store.reads.sequence;
      store.wait.clear();
      patchState(
        store,
        cursor === null ? { ...EMPTY } : { loadingMore: true, error: null, status: 'ready' },
      );
      try {
        const page = await store.data.list(projectId, {
          limit: PAGE_LIMIT,
          ...(cursor === null ? {} : { cursor }),
        });
        if (sequence !== store.reads.sequence) return;
        const step = takeKeysetPage({
          cursor,
          items: page.items,
          nextCursor: page.next_cursor,
          seen: store.reads.seen,
          keyOf: (release) => release.release_id,
          refusals: { cursorRepeated: stalled(), pageWithoutNewRows: stalled() },
        });
        if (step.outcome === 'refused') return fail(cursor, step.error);
        store.reads.seen = step.seen;
        patchState(store, {
          releases: cursor === null ? step.fresh : [...store.releases(), ...step.fresh],
          nextCursor: step.nextCursor,
          status: 'ready',
          loadingMore: false,
        });
      } catch (error) {
        if (sequence !== store.reads.sequence) return;
        if (!isApiRequestError(error)) throw error;
        fail(cursor, error.error);
      }
    }

    /** A failed first page replaces the list; a failed later page keeps what was read. */
    function fail(cursor: string | null, error: ApiError): void {
      store.wait.start(error.retryAfterSeconds);
      patchState(store, {
        status: cursor === null ? 'error' : 'ready',
        error,
        loadingMore: false,
      });
    }

    return {
      open(projectId: string): void {
        if (store.reads.projectId === projectId) return;
        store.reads.projectId = projectId;
        void read(null);
      },
      /** The failed read again: the first page, or the page after those already shown. */
      retry(): void {
        if (!store.wait.ready() || store.loadingMore()) return;
        void read(store.releases().length === 0 ? null : store.nextCursor());
      },
      async loadMore(): Promise<void> {
        const cursor = store.nextCursor();
        if (cursor === null || store.loadingMore() || !store.wait.ready()) return;
        await read(cursor);
      },
    };
  }),
  withHooks((store) => ({
    onDestroy: () => {
      store.reads.sequence += 1;
      store.wait.clear();
    },
  })),
);
