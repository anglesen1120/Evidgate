// The files of one run, or of one attempt of it, one cursor page at a time, and the presses that
// open or download one of them. Nothing polls, and a signed address is asked for on each press.

import { computed, DestroyRef, inject, linkedSignal, resource } from '@angular/core';
import {
  patchState,
  signalMethod,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RunArtifact, RunArtifactPage } from '@evidgate/sdk';

import { ArtifactDataService } from '../../core/data/artifact-data.service';
import { isApiRequestError, type ApiError } from '../../core/http/api-error';
import { createRetryAfterWait } from '../../core/http/retry';
import { OPEN_DOWNLOAD, OPEN_PENDING_TAB } from '../browser/signed-url';

export interface RunFilesScope {
  readonly runId: string;
  readonly executionKey: string | null;
  readonly attemptNo: number | null;
}

export type FileAction = 'view' | 'download';

export interface FileRowState {
  /** The last press, which a retry repeats. */
  readonly action: FileAction;
  readonly busy: boolean;
  readonly error: ApiError | null;
  /** The press whose answer could not be followed, or whose tab the browser refused. */
  readonly notice: 'unopenable' | 'download-failed' | 'blocked' | null;
}

export type FileAnnouncement = 'preparing' | 'opened' | 'downloaded' | null;

interface RunFilesState {
  readonly scope: RunFilesScope | null;
  readonly pageSize: number;
  readonly rows: Readonly<Record<string, FileRowState>>;
  readonly announcement: FileAnnouncement;
}

interface Selection {
  readonly scope: RunFilesScope | null;
  readonly pageSize: number;
  readonly pageIndex: number;
  readonly cursors: readonly (string | undefined)[];
}

interface LoadedPage {
  readonly selection: Selection;
  readonly data: RunArtifactPage;
}

const PAGE_SIZES = [20, 50, 100];
const IDLE = { busy: false, error: null, notice: null } as const;

const UNRESOLVED: ApiError = {
  kind: 'unexpected',
  status: 0,
  code: 'request_unresolved',
  message: $localize`:@@shared.run-files.unresolved:The request did not complete. Try again.`,
  requestId: null,
  retryable: true,
  details: [],
  retryAfterSeconds: null,
};

/** Fails closed: a file the server gives a reason for, or says nothing about, offers no action. */
export function isAvailable(file: RunArtifact): boolean {
  return file.unavailable_reason === null && !file.content_gated;
}

/** The refusals that name a wait before the same press may be repeated. */
const WAITS: ReadonlySet<ApiError['kind']> = new Set(['rate_limited', 'unavailable']);

export const RunFilesStore = signalStore(
  withState<RunFilesState>({ scope: null, pageSize: 20, rows: {}, announcement: null }),
  withProps(() => ({
    _data: inject(ArtifactDataService),
    _download: inject(OPEN_DOWNLOAD),
    _openTab: inject(OPEN_PENDING_TAB),
    _destroy: inject(DestroyRef),
    _listWait: createRetryAfterWait(),
    _actionWait: createRetryAfterWait(),
  })),
  withProps((store) => ({
    _selection: linkedSignal<Selection>(() => ({
      scope: store.scope(),
      pageSize: store.pageSize(),
      pageIndex: 0,
      cursors: [undefined],
    })),
  })),
  withProps((store) => ({
    _page: resource({
      params: () => (store._selection().scope ? store._selection() : undefined),
      loader: async ({ params, abortSignal }): Promise<LoadedPage> => {
        const scope = params.scope!;
        const cursor = params.cursors[params.pageIndex];
        try {
          const data = await store._data.listRunArtifacts(
            scope.runId,
            {
              limit: params.pageSize,
              ...(cursor ? { cursor } : {}),
              ...(scope.executionKey !== null && scope.attemptNo !== null
                ? { execution_key: scope.executionKey, attempt_no: scope.attemptNo }
                : {}),
            },
            abortSignal,
          );
          return { selection: params, data };
        } catch (cause) {
          if (isApiRequestError(cause) && WAITS.has(cause.error.kind)) {
            store._listWait.start(cause.error.retryAfterSeconds);
          }
          throw cause;
        }
      },
    }),
  })),
  withProps((store) => ({
    // The page on screen stays, with its controls, until the one asked for replaces it.
    _shown: linkedSignal<
      { selection: Selection; page: LoadedPage | undefined },
      LoadedPage | undefined
    >({
      source: () => ({
        selection: store._selection(),
        page: store._page.hasValue() ? store._page.value() : undefined,
      }),
      computation: ({ selection, page }, previous) => {
        const next = page ?? previous?.value;
        return next?.selection.scope === selection.scope &&
          next?.selection.pageSize === selection.pageSize
          ? next
          : undefined;
      },
    }),
  })),
  withComputed((store) => ({
    files: computed(() => store._shown()?.data.items ?? []),
    hasPage: computed(() => store._shown() !== undefined),
    pageNumber: computed(
      () => (store._shown()?.selection.pageIndex ?? store._selection().pageIndex) + 1,
    ),
    loading: computed(() => store._page.isLoading()),
    hasNext: computed(() => !!store._shown()?.data.next_cursor),
    loadError: computed(() => {
      const failure = store._page.error();
      if (!failure) return null;
      return isApiRequestError(failure) ? failure.error : UNRESOLVED;
    }),
    listReady: computed(() => store._listWait.ready()),
    actionsReady: computed(() => store._actionWait.ready()),
  })),
  withMethods((store) => {
    function setRow(id: string, row: FileRowState): void {
      patchState(store, ({ rows }) => ({ rows: { ...rows, [id]: row } }));
    }
    async function request(file: RunArtifact, action: FileAction): Promise<void> {
      const id = file.artifact_id;
      if (!isAvailable(file) || store.rows()[id]?.busy || !store._actionWait.ready()) return;
      // The tab has to exist before the first await, while the press is still being handled.
      const tab = action === 'view' ? store._openTab() : null;
      const idle = { ...IDLE, action };
      if (action === 'view' && !tab) {
        setRow(id, { ...idle, notice: 'blocked' });
        return;
      }
      setRow(id, { ...idle, busy: true });
      patchState(store, { announcement: 'preparing' });
      try {
        const answer = await store._data.getDownloadUrl(id);
        if (store._destroy.destroyed) {
          tab?.close();
          return;
        }
        const followed = tab ? tab.show(answer.view_url) : store._download(answer.download_url);
        if (!followed) tab?.close();
        setRow(id, {
          ...idle,
          notice: followed ? null : tab ? 'unopenable' : 'download-failed',
        });
        patchState(store, {
          announcement: followed ? (tab ? 'opened' : 'downloaded') : null,
        });
      } catch (cause) {
        tab?.close();
        if (store._destroy.destroyed) return;
        patchState(store, { announcement: null });
        if (!isApiRequestError(cause)) {
          setRow(id, idle);
          throw cause;
        }
        if (WAITS.has(cause.error.kind)) store._actionWait.start(cause.error.retryAfterSeconds);
        setRow(id, { ...idle, error: cause.error });
      }
    }
    return {
      connect: signalMethod<RunFilesScope>((scope) =>
        patchState(store, { scope, rows: {}, announcement: null }),
      ),
      setPageSize(pageSize: number): void {
        if (PAGE_SIZES.includes(pageSize)) patchState(store, { pageSize });
      },
      next(): void {
        const shown = store._shown();
        const cursor = shown?.data.next_cursor;
        if (!cursor || store.loading()) return;
        const { selection } = shown;
        store._selection.set({
          ...selection,
          cursors: [...selection.cursors.slice(0, selection.pageIndex + 1), cursor],
          pageIndex: selection.pageIndex + 1,
        });
      },
      previous(): void {
        const selection = store._shown()?.selection;
        if (!selection || selection.pageIndex === 0 || store.loading()) return;
        store._selection.set({ ...selection, pageIndex: selection.pageIndex - 1 });
      },
      retryList(): void {
        if (store._listWait.ready()) store._page.reload();
      },
      request,
      retry(file: RunArtifact): void {
        const row = store.rows()[file.artifact_id];
        if (row) void request(file, row.action);
      },
    };
  }),
  withHooks((store) => ({
    onDestroy(): void {
      store._listWait.clear();
      store._actionWait.clear();
    },
  })),
);
