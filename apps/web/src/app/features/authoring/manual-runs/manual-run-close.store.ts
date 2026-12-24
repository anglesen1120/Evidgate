// Closing a manual run from its dialog: a fresh summary for the counts the dialog names, then
// one close intent whose Idempotency-Key is kept until the server answers (a retry after an
// unknown outcome reuses it; a definitive refusal ends it so the next press is a new action).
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
import type { ManualRunCloseDto } from '@evidgate/sdk';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { SessionStore } from '../../../core/session/session.store';
import { isUnknownOutcome, type Load, type OutcomeCounts } from './manual-run.model';
import { ManualRunsRoute } from './manual-runs-route';

export type CloseState = 'idle' | 'sending' | 'unknown' | 'refused';

export interface CloseStoreState {
  readonly countsStatus: Load;
  readonly counts: OutcomeCounts | null;
  readonly countsError: ApiError | null;
  readonly state: CloseState;
  readonly failure: ApiError | null;
}

const EMPTY: CloseStoreState = {
  countsStatus: 'idle',
  counts: null,
  countsError: null,
  state: 'idle',
  failure: null,
};

export const ManualRunCloseStore = signalStore(
  withState<CloseStoreState>(EMPTY),
  withProps(() => ({
    data: inject(ManualRunsDataService),
    route: inject(ManualRunsRoute),
    session: inject(SessionStore),
    intent: new KeyedIntent(),
    countsAbort: { current: null as AbortController | null },
    closeAbort: { current: null as AbortController | null },
  })),
  withComputed((store) => ({
    /** The dialog disables confirm while the fresh counts are loading or failed. */
    canConfirm: computed(() => store.countsStatus() === 'ready' && store.state() !== 'sending'),
  })),
  withMethods((store) => ({
    /** Reads a fresh summary of the route's run for the dialog's totals. */
    async loadCounts(): Promise<void> {
      store.countsAbort.current?.abort();
      const runId = store.route.manualRunId();
      if (runId === null) {
        store.countsAbort.current = null;
        patchState(store, { countsStatus: 'idle', counts: null, countsError: null });
        return;
      }
      const abort = new AbortController();
      store.countsAbort.current = abort;
      const { signal } = abort;
      patchState(store, { countsStatus: 'loading', counts: null, countsError: null });
      try {
        const summary = await store.data.summary(runId, signal);
        if (signal.aborted || store.route.manualRunId() !== runId) return;
        patchState(store, { countsStatus: 'ready', counts: summary.counts, countsError: null });
      } catch (error) {
        if (signal.aborted || store.route.manualRunId() !== runId) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, { countsStatus: 'error', counts: null, countsError: error.error });
      }
    },

    /** Sends the one close intent; returns the receipt only on 2xx. */
    async confirm(): Promise<ManualRunCloseDto | null> {
      const runId = store.route.manualRunId();
      if (runId === null || store.state() === 'sending') return null;
      const key = store.intent.keyFor({ runId });
      store.closeAbort.current?.abort();
      const abort = new AbortController();
      store.closeAbort.current = abort;
      const { signal } = abort;
      patchState(store, { state: 'sending', failure: null });
      try {
        const receipt = await store.data.close(runId, key, signal);
        if (signal.aborted || store.route.manualRunId() !== runId) return null;
        store.intent.settle(null);
        patchState(store, { state: 'idle', failure: null });
        return receipt;
      } catch (error) {
        if (signal.aborted || store.route.manualRunId() !== runId) return null;
        if (!isApiRequestError(error)) throw error;
        if (isUnknownOutcome(error.error)) {
          patchState(store, { state: 'unknown', failure: error.error });
          return null;
        }
        store.intent.settle(error.error);
        patchState(store, { state: 'refused', failure: error.error });
        return null;
      }
    },

    /** Drops counts and any close failure (dialog close/reopen, another run). */
    reset(): void {
      store.countsAbort.current?.abort();
      store.closeAbort.current?.abort();
      store.countsAbort.current = null;
      store.closeAbort.current = null;
      patchState(store, EMPTY);
    },
  })),
  withHooks((store) => {
    let unregister: (() => void) | undefined;
    return {
      onInit: () => {
        unregister = store.session.onSessionEnd(() => {
          store.intent.settle(null);
          store.reset();
        });
      },
      onDestroy: () => {
        unregister?.();
        store.intent.settle(null);
        store.reset();
      },
    };
  }),
);
