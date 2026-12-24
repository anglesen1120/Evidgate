// The revisions of the one plan whose history is open, newest first. An answer for a plan that is no
// longer open is dropped.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';
import { takeKeysetPage } from '@web/shared/keyset-walk';

import { OperatorApi } from '../api/operator-api';
import { readPlanPageWire, type PlanRevision } from './plan-wire';
import { pageQuery, pageRefusals } from './read-pages';

const PAGE_SIZE = 20;

interface HistoryState {
  readonly code: string | null;
  readonly items: readonly PlanRevision[];
  readonly seen: ReadonlySet<string>;
  readonly nextCursor: string | null;
  readonly loading: boolean;
  readonly error: ApiError | null;
}

const CLOSED: HistoryState = {
  code: null,
  items: [],
  seen: new Set(),
  nextCursor: null,
  loading: false,
  error: null,
};

export const PlanHistoryStore = signalStore(
  withState(CLOSED),
  withMethods((store, api = inject(OperatorApi)) => {
    const read = async (code: string, cursor: string | null): Promise<void> => {
      patchState(store, { loading: true, error: null });
      try {
        const path = `/plans/${encodeURIComponent(code)}${pageQuery(PAGE_SIZE, cursor)}`;
        const { value } = await api.call('GET', path, readPlanPageWire);
        if (store.code() !== code) return;
        const step = takeKeysetPage({
          cursor,
          items: value.items,
          nextCursor: value.nextCursor,
          seen: store.seen(),
          keyOf: (revision) => revision.id,
          refusals: pageRefusals(),
        });
        if (step.outcome === 'refused') {
          patchState(store, { loading: false, error: step.error });
          return;
        }
        patchState(store, {
          items: cursor === null ? step.fresh : [...store.items(), ...step.fresh],
          seen: step.seen,
          nextCursor: step.nextCursor,
          loading: false,
        });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        if (store.code() === code) patchState(store, { loading: false, error: failure.error });
      }
    };

    return {
      async open(code: string): Promise<void> {
        patchState(store, { ...CLOSED, code });
        await read(code, null);
      },
      async older(): Promise<void> {
        const code = store.code();
        const cursor = store.nextCursor();
        if (code === null || cursor === null || store.loading()) return;
        await read(code, cursor);
      },
      async reload(): Promise<void> {
        const code = store.code();
        if (code !== null) await read(code, null);
      },
      close(): void {
        patchState(store, CLOSED);
      },
    };
  }),
);

export type PlanHistoryStore = InstanceType<typeof PlanHistoryStore>;
