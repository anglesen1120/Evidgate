// The organization directory, one page at a time. Only the current page and the cursors that led to
// it are kept.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withProps, withState } from '@ngrx/signals';
import { type ApiError, ApiRequestError, isApiRequestError } from '@web/core/http/api-error';

import { OperatorApi } from '../api/operator-api';
import { pageQuery, pageRefusals } from '../plans/read-pages';
import { type DirectoryRow, readDirectoryWire } from './tenant-wire';

export const DIRECTORY_PAGE_SIZE = 20;

interface State {
  /** `null` until a page was read; a failed read shows no stale page. */
  readonly rows: readonly DirectoryRow[] | null;
  readonly loading: boolean;
  readonly error: ApiError | null;
  readonly cursor: string | null;
  readonly nextCursor: string | null;
  /** Cursors of the pages before this one, oldest first. */
  readonly earlier: readonly (string | null)[];
}

const INITIAL: State = {
  rows: null,
  loading: false,
  error: null,
  cursor: null,
  nextCursor: null,
  earlier: [],
};

export const DirectoryStore = signalStore(
  withState(INITIAL),
  withProps(() => ({ _api: inject(OperatorApi) })),
  withMethods((store) => {
    const read = async (
      cursor: string | null,
      earlier: readonly (string | null)[],
    ): Promise<void> => {
      if (store.loading()) return;
      patchState(store, { loading: true, error: null });
      try {
        const path = `/orgs${pageQuery(DIRECTORY_PAGE_SIZE, cursor)}`;
        const { value } = await store._api.call('GET', path, readDirectoryWire);
        // A cursor that answers itself would page in a circle.
        if (value.nextCursor !== null && value.nextCursor === cursor) {
          throw new ApiRequestError(pageRefusals().cursorRepeated);
        }
        patchState(store, {
          rows: value.items,
          cursor,
          earlier,
          nextCursor: value.nextCursor,
          loading: false,
        });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        patchState(store, { rows: null, loading: false, error: failure.error, cursor, earlier });
      }
    };

    return {
      first: () => read(null, []),
      next(): Promise<void> {
        const next = store.nextCursor();
        return next === null ? Promise.resolve() : read(next, [...store.earlier(), store.cursor()]);
      },
      previous(): Promise<void> {
        const earlier = store.earlier();
        return earlier.length === 0
          ? Promise.resolve()
          : read(earlier[earlier.length - 1] ?? null, earlier.slice(0, -1));
      },
      /** A refused cursor cannot be asked for again, so that one starts over. */
      retry(): Promise<void> {
        return store.error()?.kind === 'validation'
          ? read(null, [])
          : read(store.cursor(), store.earlier());
      },
    };
  }),
);

export type DirectoryStore = InstanceType<typeof DirectoryStore>;
