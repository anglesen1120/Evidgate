import { computed, inject, linkedSignal, resource } from '@angular/core';
import type { SupportGrantList } from '@evidgate/sdk';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { SupportGrantsDataService } from '../../../core/data/support-grants-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import type { Intent } from '../../../core/http/intent';
import { SessionStore } from '../../../core/session/session.store';
import { ActiveSupportStore } from './active-support.store';
import type { SupportAction } from './support-access.copy';

const UNRESOLVED: ApiError = {
  kind: 'unexpected',
  status: 0,
  code: 'request_unresolved',
  message: $localize`:@@settings.support.error.unresolved:The request did not complete. Try again.`,
  requestId: null,
  retryable: true,
  details: [],
  retryAfterSeconds: null,
};

interface LoadedPage {
  readonly orgId: string;
  readonly pageIndex: number;
  readonly pageSize: number;
  readonly data: SupportGrantList;
}

export const SupportAccessStore = signalStore(
  withState<{ pageSize: number; busy: boolean; decisionError: ApiError | null; revision: number }>({
    pageSize: 20,
    busy: false,
    decisionError: null,
    revision: 0,
  }),
  withProps(() => {
    const session = inject(SessionStore);
    const orgId = computed(() => session.currentOrg()?.id ?? null);
    return {
      orgId,
      _selection: linkedSignal(() => ({
        orgId: orgId(),
        pageIndex: 0,
        cursors: [undefined] as readonly (string | undefined)[],
      })),
    };
  }),
  withProps((store) => {
    const data = inject(SupportGrantsDataService);
    const page = resource({
      params: () => {
        const selection = store._selection();
        if (selection.orgId === null) return undefined;
        return {
          orgId: selection.orgId,
          pageIndex: selection.pageIndex,
          pageSize: store.pageSize(),
          cursor: selection.cursors[selection.pageIndex],
          revision: store.revision(),
        };
      },
      loader: async ({ params, abortSignal }): Promise<LoadedPage> => ({
        orgId: params.orgId,
        pageIndex: params.pageIndex,
        pageSize: params.pageSize,
        data: await data.list(
          params.orgId,
          { limit: params.pageSize, cursor: params.cursor },
          abortSignal,
        ),
      }),
    });
    // The page on screen stays while its replacement loads or fails, so an open dialog keeps its row.
    const displayed = linkedSignal<
      { orgId: string | null; pageSize: number; page: LoadedPage | undefined },
      LoadedPage | undefined
    >({
      source: () => ({
        orgId: store.orgId(),
        pageSize: store.pageSize(),
        page: page.hasValue() ? page.value() : undefined,
      }),
      computation: ({ orgId, pageSize, page: loaded }, previous) => {
        const candidate = loaded ?? previous?.value;
        return candidate?.orgId === orgId && candidate.pageSize === pageSize
          ? candidate
          : undefined;
      },
    });
    return { _page: page, _displayed: displayed };
  }),
  withComputed((store) => ({
    hasPage: computed(() => store._displayed() !== undefined),
    rows: computed(() => store._displayed()?.data.items ?? []),
    pageIndex: computed(() => store._displayed()?.pageIndex ?? store._selection().pageIndex),
    nextCursor: computed(() => store._displayed()?.data.next_cursor ?? null),
    phase: computed<'loading' | 'ready' | 'error'>(() => {
      if (store.orgId() === null || store._page.isLoading()) return 'loading';
      return store._page.error() ? 'error' : 'ready';
    }),
    loadError: computed(() => {
      const error = store._page.error();
      if (!error) return null;
      return isApiRequestError(error) ? error.error : UNRESOLVED;
    }),
  })),
  withMethods((store) => {
    const data = inject(SupportGrantsDataService);
    const active = inject(ActiveSupportStore);
    function reload(): void {
      patchState(store, (state) => ({ revision: state.revision + 1 }));
      active.reload();
    }
    return {
      reload,
      setPageSize(pageSize: number): void {
        if (store.phase() !== 'ready' || ![20, 50, 100].includes(pageSize)) return;
        patchState(store, { pageSize });
        store._selection.update((value) => ({ ...value, pageIndex: 0, cursors: [undefined] }));
      },
      next(): void {
        const cursor = store.nextCursor();
        const { cursors, pageIndex } = store._selection();
        // A server that repeats a cursor would otherwise page in a circle.
        if (!cursor || store.phase() !== 'ready' || cursors.includes(cursor)) return;
        store._selection.update((value) => ({
          ...value,
          cursors: [...cursors.slice(0, pageIndex + 1), cursor],
          pageIndex: pageIndex + 1,
        }));
      },
      previous(): void {
        if (store.phase() !== 'ready' || store._selection().pageIndex === 0) return;
        store._selection.update((value) => ({ ...value, pageIndex: value.pageIndex - 1 }));
      },
      clearDecision(): void {
        patchState(store, { decisionError: null });
      },
      /** Sends one request at a time; a second press while one is in flight is dropped. */
      async decide(action: SupportAction, grantId: string, intent: Intent): Promise<boolean> {
        if (store.busy()) return false;
        patchState(store, { busy: true, decisionError: null });
        try {
          await data[action](grantId, intent);
        } catch (error) {
          const decisionError = isApiRequestError(error) ? error.error : UNRESOLVED;
          patchState(store, { busy: false, decisionError });
          return false;
        }
        patchState(store, { busy: false });
        reload();
        return true;
      },
    };
  }),
);
