// The revisions of the one plan whose history is open, newest first. An answer overtaken by a later
// read or by closing is dropped.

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
  /** A page has been read, so the number of rows shown means something. */
  readonly loaded: boolean;
  readonly loading: boolean;
  readonly error: ApiError | null;
}

const CLOSED: HistoryState = {
  code: null,
  items: [],
  seen: new Set(),
  nextCursor: null,
  loaded: false,
  loading: false,
  error: null,
};

export const PlanHistoryStore = signalStore(
  withState(CLOSED),
  withMethods((store, api = inject(OperatorApi)) => {
    let latest = 0;
    const read = async (code: string, cursor: string | null): Promise<void> => {
      // A page asked for before a reload continues from a cursor that no longer lines up.
      const turn = ++latest;
      patchState(store, { loading: true, error: null });
      try {
        const path = `/plans/${encodeURIComponent(code)}${pageQuery(PAGE_SIZE, cursor)}`;
        const { value } = await api.call('GET', path, readPlanPageWire);
        if (turn !== latest) return;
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
          loaded: true,
          loading: false,
        });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        if (turn === latest) patchState(store, { loading: false, error: failure.error });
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
        latest += 1;
        patchState(store, CLOSED);
      },
    };
  }),
);

export type PlanHistoryStore = InstanceType<typeof PlanHistoryStore>;
