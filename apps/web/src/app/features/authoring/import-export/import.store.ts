import { computed, inject, resource, signal } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { AuthoringVersionListResponse, ImportResponse } from '@evidgate/sdk';
import { SessionStore } from '../../../core/session/session.store';
import { createIntent } from '../../../core/http/intent';
import { ApiRequestError, isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ImportExportDataService } from './import-export-data.service';
import {
  AUTHORING_READ,
  AUTHORING_WRITE,
  IMPEX_COPY,
  importFailure,
  importSizeError,
} from './import-export.copy';
import { IMPORT_BYTE_CAP, parseLocalPreview, type ImportFormat } from './local-file-preview';

interface ImportWork {
  readonly project: string | null;
  readonly file: File | null;
  readonly format: ImportFormat;
  readonly key: string | null;
  readonly commitKey: string | null;
  readonly pending: boolean;
  readonly stage: 'preview' | 'confirm';
  readonly report: ImportResponse | null;
  readonly committed: ImportResponse | null;
  readonly error: ApiError | null;
}
const EMPTY: ImportWork = {
  project: null,
  file: null,
  format: 'csv',
  key: null,
  commitKey: null,
  pending: false,
  stage: 'preview',
  report: null,
  committed: null,
  error: null,
};

/** A workbook or Markdown extension fixes the format; other files leave the choice open. */
function lockedFormat(file: File | null): 'xlsx' | 'markdown' | null {
  const name = file?.name.toLowerCase() ?? '';
  if (name.endsWith('.xlsx')) return 'xlsx';
  return name.endsWith('.md') ? 'markdown' : null;
}

export const ImportStore = signalStore(
  withState({
    current: EMPTY,
    historyCursor: null as string | null,
    historyPageSize: 20,
    historyTarget: 1,
    historyCursors: [null] as readonly (string | null)[],
  }),
  withProps(() => ({
    _session: inject(SessionStore),
    _policy: inject(NarrowMutationPolicy),
    _data: inject(ImportExportDataService),
    _wait: createRetryAfterWait(),
    _historyWait: createRetryAfterWait(),
  })),
  withComputed((store) => ({
    work: computed(() =>
      store.current().project === store._session.currentProject()?.id ? store.current() : EMPTY,
    ),
    canWrite: computed(() => store._session.has(AUTHORING_WRITE)),
    canReadHistory: computed(() => store._session.has(AUTHORING_READ)),
  })),
  withComputed((store) => ({
    formatLocked: computed(() => lockedFormat(store.work().file) !== null),
  })),
  withProps((store) => ({
    // The preview is a local read of the picked file, so its resource must reload only when the
    // file or the chosen format changes. Comparing by identity keeps a refusal or a server report
    // (which also changes `work()`) from dropping rows already parsed from the file.
    _localSource: computed(
      () => {
        const work = store.work();
        return work.file && work.file.size <= IMPORT_BYTE_CAP
          ? { file: work.file, format: work.format }
          : undefined;
      },
      {
        equal: (previous, next) =>
          previous?.file === next?.file && previous?.format === next?.format,
      },
    ),
  })),
  withProps((store) => ({
    local: resource({
      params: () => store._localSource(),
      loader: async ({ params }) =>
        parseLocalPreview(
          params.format === 'xlsx' || params.format === 'markdown' ? '' : await params.file.text(),
          params.format,
        ),
    }),
  })),
  withProps((store) => ({
    _historySource: computed(
      () => {
        const work = store.work();
        return work.file && work.project && store.canReadHistory()
          ? {
              project: work.project,
              batch: work.committed?.batch_id ?? null,
              cursor: store.historyCursor(),
              limit: store.historyPageSize(),
              target: store.historyTarget(),
            }
          : undefined;
      },
      {
        equal: (a, b) =>
          a?.project === b?.project &&
          a?.batch === b?.batch &&
          a?.cursor === b?.cursor &&
          a?.limit === b?.limit &&
          a?.target === b?.target,
      },
    ),
  })),
  withProps((store) => {
    const snapshot = signal<{
      project: string;
      limit: number;
      number: number;
      page: AuthoringVersionListResponse;
    } | null>(null);
    return {
      _historySnapshot: snapshot.asReadonly(),
      _forgetHistory: () => {
        snapshot.set(null);
      },
      history: resource({
        params: () => store._historySource(),
        loader: async ({ params, abortSignal }) => {
          try {
            const page = await store._data.listVersions(
              params.project,
              abortSignal,
              params.cursor ?? undefined,
              params.limit,
            );
            if (!abortSignal.aborted) {
              const cursors = [
                ...store.historyCursors().slice(0, params.target - 1),
                params.cursor,
              ];
              if (page.next_cursor !== null && cursors.includes(page.next_cursor)) {
                throw new ApiRequestError({
                  kind: 'unexpected',
                  status: 0,
                  code: 'repeated_cursor',
                  message: IMPEX_COPY.historyFailed,
                  requestId: null,
                  retryable: true,
                  retryAfterSeconds: null,
                  details: [],
                });
              }
              snapshot.set({
                project: params.project,
                limit: params.limit,
                number: params.target,
                page,
              });
              patchState(store, { historyCursors: cursors });
              store._historyWait.clear();
            }
            return {
              page,
              error: null,
              number: params.target,
              project: params.project,
              limit: params.limit,
            };
          } catch (cause) {
            if (!isApiRequestError(cause)) throw cause;
            const transient =
              cause.error.kind === 'rate_limited' ||
              cause.error.kind === 'unavailable' ||
              cause.error.kind === 'timeout' ||
              cause.error.kind === 'network' ||
              cause.error.code === 'repeated_cursor';
            if (!abortSignal.aborted) {
              store._historyWait.start(cause.error.retryAfterSeconds);
              if (!transient) snapshot.set(null);
            }
            const cached = snapshot();
            const retained =
              transient && cached?.project === params.project && cached.limit === params.limit
                ? cached
                : null;
            const page = retained?.page ?? null;
            const error = {
              ...cause.error,
              message: page ? IMPEX_COPY.historyStale : IMPEX_COPY.historyFailed,
            };
            return {
              page,
              error,
              number: retained?.number ?? params.target,
              project: params.project,
              limit: params.limit,
            };
          }
        },
      }),
    };
  }),
  withComputed((store) => ({
    historyDisplay: computed(() => {
      if (!store.canReadHistory() || !store.work().file) return null;
      if (store.history.hasValue()) {
        const value = store.history.value();
        if (value.project === store.work().project && value.limit === store.historyPageSize())
          return value;
      }
      const cached = store._historySnapshot();
      return cached?.project === store.work().project && cached.limit === store.historyPageSize()
        ? { page: cached.page, error: null, number: cached.number }
        : null;
    }),
    retryReady: computed(() => store._wait.ready()),
    historyRetryReady: computed(() => store._historyWait.ready()),
    canConfirm: computed(() => {
      const work = store.work();
      return (
        store.canWrite() &&
        !work.pending &&
        work.report !== null &&
        work.committed === null &&
        work.error === null
      );
    }),
  })),
  withComputed((store) => ({
    historyPage: computed(() => store.historyDisplay()?.number ?? 1),
  })),
  withMethods((store) => {
    let controller: AbortController | null = null;
    let unregister: (() => void) | null = null;
    const update = (value: Partial<ImportWork>): void =>
      patchState(store, { current: { ...store.current(), ...value } });
    const refreshHistory = (): void => {
      if (!store.historyRetryReady() || store.history.isLoading() || !store._historySource())
        return;
      if (store.historyCursor() || store.historyTarget() !== 1) {
        patchState(store, { historyCursor: null, historyTarget: 1 });
      } else store.history.reload();
    };
    const owns = (work: ImportWork): boolean =>
      work.key === store.work().key && work.project === store._session.currentProject()?.id;
    const cancel = (): void => {
      controller?.abort();
      controller = null;
      update({ pending: false });
    };
    const reset = (): void => {
      cancel();
      store._wait.clear();
      store._historyWait.clear();
      store._forgetHistory();
      patchState(store, {
        current: EMPTY,
        historyCursor: null,
        historyTarget: 1,
        historyCursors: [null],
      });
    };

    async function send(dryRun: boolean): Promise<void> {
      const work = store.work();
      if (
        !work.file ||
        !work.project ||
        !work.key ||
        work.pending ||
        !store._policy.allowsMutation() ||
        !store._session.has(AUTHORING_WRITE) ||
        !store._wait.ready()
      )
        return;
      if (work.file.size > IMPORT_BYTE_CAP) {
        update({ error: importSizeError(work.file, work.format), report: null });
        return;
      }
      if (!dryRun && !store.canConfirm() && !(work.stage === 'confirm' && work.error?.retryable))
        return;
      if (dryRun && work.stage === 'confirm') return;
      const intentKey = dryRun ? work.key : (work.commitKey ?? createIntent().idempotencyKey);
      const active = new AbortController();
      controller = active;
      update({
        pending: true,
        error: null,
        stage: dryRun ? 'preview' : 'confirm',
        ...(!dryRun ? { commitKey: intentKey } : {}),
        ...(dryRun ? { report: null, committed: null } : {}),
      });
      try {
        const report = await store._data.importFile(
          work.project,
          work.file,
          work.format,
          dryRun,
          intentKey,
          active.signal,
        );
        if (owns(work) && !active.signal.aborted) {
          update(dryRun ? { report } : { committed: report });
          if (!dryRun && report.batch_id !== null) {
            patchState(store, { historyCursor: null, historyTarget: 1 });
          }
        }
      } catch (cause) {
        if (active.signal.aborted || !owns(work)) return;
        if (!isApiRequestError(cause)) throw cause;
        const error = { ...cause.error, message: importFailure(cause.error) };
        update({ error, ...(error.kind === 'validation' ? { report: null } : {}) });
        store._wait.start(error.retryAfterSeconds);
      } finally {
        if (controller === active) controller = null;
        if (owns(work) && !active.signal.aborted) update({ pending: false });
      }
    }

    return {
      selectFile(file: File | null): void {
        if (!store._policy.allowsMutation() || !store.canWrite()) return;
        reset();
        const format =
          lockedFormat(file) ?? (file?.name.toLowerCase().endsWith('.json') ? 'json' : 'csv');
        update({
          file,
          project: store._session.currentProject()?.id ?? null,
          format,
          key: file ? createIntent().idempotencyKey : null,
        });
        if (file && file.size > IMPORT_BYTE_CAP) update({ error: importSizeError(file, format) });
      },
      setFormat(format: ImportFormat): void {
        if (
          !store._policy.allowsMutation() ||
          !store.canWrite() ||
          store.work().pending ||
          store.formatLocked() ||
          format === store.work().format
        )
          return;
        cancel();
        store._wait.clear();
        update({
          format,
          key: store.work().file ? createIntent().idempotencyKey : null,
          commitKey: null,
          report: null,
          committed: null,
          error: null,
          stage: 'preview',
        });
      },
      preview: () => send(true),
      confirm: () => send(false),
      retry: () => send(store.work().stage === 'preview'),
      cancel,
      refreshHistory,
      nextHistory(): void {
        const result = store.historyDisplay();
        const cursor = result?.page?.next_cursor;
        if (cursor && store.historyRetryReady() && !store.history.isLoading()) {
          patchState(store, { historyCursor: cursor, historyTarget: store.historyPage() + 1 });
        }
      },
      previousHistory(): void {
        const target = store.historyPage() - 1;
        if (target < 1 || !store.historyRetryReady() || store.history.isLoading()) return;
        patchState(store, {
          historyCursor: store.historyCursors()[target - 1] ?? null,
          historyTarget: target,
        });
      },
      retryHistory(): void {
        if (store.historyRetryReady() && !store.history.isLoading()) store.history.reload();
      },
      setHistoryPageSize(size: number): void {
        if (
          ![20, 50, 100].includes(size) ||
          size === store.historyPageSize() ||
          !store.historyRetryReady() ||
          store.history.isLoading()
        )
          return;
        store._forgetHistory();
        patchState(store, {
          historyPageSize: size,
          historyCursor: null,
          historyTarget: 1,
          historyCursors: [null],
        });
      },
      _start(): void {
        unregister = store._session.onSessionEnd(reset);
      },
      _stop(): void {
        reset();
        unregister?.();
      },
    };
  }),
  withHooks({ onInit: (store) => store._start(), onDestroy: (store) => store._stop() }),
);
