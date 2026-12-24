// The summary tab of a run: totals, per feature node and per requirement from one read. A
// refresh keeps the last answer on screen and marks it stale when the read fails.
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
import type { ManualRunOutcomeSummaryDto } from '@evidgate/sdk';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import type { Load } from './manual-run.model';

interface SummaryState {
  readonly runId: string | null;
  readonly summary: ManualRunOutcomeSummaryDto | null;
  readonly status: Load;
  readonly error: ApiError | null;
  readonly stale: boolean;
}

const EMPTY: SummaryState = {
  runId: null,
  summary: null,
  status: 'idle',
  error: null,
  stale: false,
};

export const ManualRunSummaryStore = signalStore(
  withState<SummaryState>(EMPTY),
  withProps(() => ({
    data: inject(ManualRunsDataService),
    session: inject(SessionStore),
    abort: { current: null as AbortController | null },
  })),
  withComputed((store) => ({
    counts: computed(() => store.summary()?.counts ?? null),
  })),
  withMethods((store) => {
    async function read(runId: string, keep: boolean): Promise<void> {
      store.abort.current?.abort();
      const abort = new AbortController();
      store.abort.current = abort;
      const { signal } = abort;
      if (!keep)
        patchState(store, { runId, summary: null, status: 'loading', error: null, stale: false });
      else patchState(store, { runId, status: 'loading', error: null });
      try {
        const summary = await store.data.summary(runId, signal);
        if (signal.aborted) return;
        patchState(store, { summary, status: 'ready', error: null, stale: false });
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        const had = store.summary() !== null && store.runId() === runId;
        patchState(
          store,
          had
            ? { status: 'ready', error: error.error, stale: true }
            : { status: 'error', error: error.error, stale: false },
        );
      }
    }

    return {
      async load(runId: string | null): Promise<void> {
        if (runId === null) {
          store.abort.current?.abort();
          patchState(store, EMPTY);
          return;
        }
        if (store.runId() === runId && store.status() === 'ready') return;
        await read(runId, false);
      },
      async refresh(): Promise<void> {
        const runId = store.runId();
        if (runId !== null) await read(runId, store.summary() !== null);
      },
      clear(): void {
        store.abort.current?.abort();
        patchState(store, EMPTY);
      },
    };
  }),
  withHooks((store) => {
    let unregister: (() => void) | undefined;
    return {
      onInit: () => {
        unregister = store.session.onSessionEnd(() => store.clear());
      },
      onDestroy: () => {
        unregister?.();
        store.clear();
      },
    };
  }),
);
