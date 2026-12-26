// The page files of the script in the dialog: one list read, and the presses that show or download
// one file. A file's content is read only on a press, through the download gate (which records
// every read of a sensitive file), with a signed address that is used once and never kept. A change
// of script drops the list, what was shown and every answer still in flight.
import { computed, inject, resource } from '@angular/core';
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

import { ArtifactDataService } from '../../../core/data/artifact-data.service';
import { GeneratedScriptsDataService } from '../../../core/data/generated-scripts-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { PRESIGNED_READ } from '../../../core/http/presigned-read';
import { createRetryAfterWait } from '../../../core/http/retry';
import { OPEN_DOWNLOAD } from '../../../shared/browser/signed-url';
import {
  accessOf,
  OUTLINE_MAX_BYTES,
  outlineOf,
  pagesOf,
  type ScriptFile,
} from './script-files.model';

export interface ScriptFilesScope {
  readonly projectId: string;
  readonly scriptId: string;
}

export type ScriptFileAction = 'show' | 'download';

export type ShownFile =
  | { readonly kind: 'outline'; readonly text: string; readonly truncated: boolean }
  | { readonly kind: 'image'; readonly src: string };

export type ScriptFileProblem = 'download-failed' | 'unreadable' | 'too-large' | 'invalid';

export interface ScriptFileRow {
  /** The last press, which a retry repeats. */
  readonly action: ScriptFileAction;
  readonly busy: boolean;
  readonly shown: ShownFile | null;
  readonly problem: ScriptFileProblem | null;
  readonly error: ApiError | null;
}

export type ScriptFileAnnouncement = 'preparing' | 'shown' | 'downloaded' | null;

interface ScriptFilesState {
  readonly scope: ScriptFilesScope | null;
  readonly rows: Readonly<Record<string, ScriptFileRow>>;
  readonly announcement: ScriptFileAnnouncement;
  /** The file whose "Check again" last read the list, until another press. */
  readonly rechecked: string | null;
}

/** A larger screenshot is offered for download only; it is not held in the page. */
export const SCREENSHOT_SHOWN_MAX_BYTES = 16 * 1024 * 1024;

const PNG_SIGNATURE = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];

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

/** A `data:` address, the one image source the app's content security policy admits. */
function imageOf(bytes: Uint8Array<ArrayBuffer>): Promise<ShownFile | null> {
  if (!PNG_SIGNATURE.every((byte, index) => bytes[index] === byte)) return Promise.resolve(null);
  return new Promise((resolve) => {
    const reader = new FileReader();
    reader.onload = () =>
      resolve(typeof reader.result === 'string' ? { kind: 'image', src: reader.result } : null);
    reader.onerror = () => resolve(null);
    reader.readAsDataURL(new Blob([bytes], { type: 'image/png' }));
  });
}

function contentOf(file: ScriptFile, bytes: Uint8Array<ArrayBuffer>): Promise<ShownFile | null> {
  if (file.kind === 'screenshot') return imageOf(bytes);
  const outline = outlineOf(new TextDecoder().decode(bytes));
  return Promise.resolve(outline && { kind: 'outline', ...outline });
}

export const ScriptFilesStore = signalStore(
  withState<ScriptFilesState>({ scope: null, rows: {}, announcement: null, rechecked: null }),
  withProps(() => ({
    _data: inject(GeneratedScriptsDataService),
    _artifacts: inject(ArtifactDataService),
    _read: inject(PRESIGNED_READ),
    _download: inject(OPEN_DOWNLOAD),
    _listWait: createRetryAfterWait(),
    _actionWait: createRetryAfterWait(),
    _presses: new Set<AbortController>(),
  })),
  withProps((store) => ({
    _list: resource({
      params: () => store.scope() ?? undefined,
      loader: async ({ params, abortSignal }) => {
        try {
          return await store._data.files(params.projectId, params.scriptId, abortSignal);
        } catch (cause) {
          if (isApiRequestError(cause)) store._listWait.start(cause.error.retryAfterSeconds);
          throw cause;
        }
      },
    }),
  })),
  withComputed((store) => ({
    /** Null until the list of this script has answered. */
    pages: computed(() => (store._list.hasValue() ? pagesOf(store._list.value().items) : null)),
    loading: computed(() => store._list.isLoading()),
    listError: computed(() => {
      const failure = store._list.error();
      if (!failure) return null;
      return isApiRequestError(failure) ? failure.error : UNRESOLVED;
    }),
    listReady: computed(() => store._listWait.ready()),
    actionsReady: computed(() => store._actionWait.ready()),
  })),
  withMethods((store) => {
    function setRow(id: string, row: ScriptFileRow): void {
      patchState(store, ({ rows }) => ({ rows: { ...rows, [id]: row } }));
    }

    function abortPresses(): void {
      for (const press of store._presses) press.abort();
      store._presses.clear();
    }

    async function follow(
      file: ScriptFile,
      action: ScriptFileAction,
      signal: AbortSignal,
    ): Promise<void> {
      const id = file.artifact_id;
      const idle = { action, busy: false, shown: null, problem: null, error: null };
      const held = store.rows()[id]?.shown ?? null;
      const answer = await store._artifacts.getDownloadUrl(id);
      if (signal.aborted) return;
      if (action === 'download') {
        const started = store._download(answer.download_url);
        setRow(id, { ...idle, shown: held, problem: started ? null : 'download-failed' });
        patchState(store, { announcement: started ? 'downloaded' : null });
        return;
      }
      const result = await store._read({
        url: answer.download_url,
        maxBytes: file.kind === 'screenshot' ? SCREENSHOT_SHOWN_MAX_BYTES : OUTLINE_MAX_BYTES,
        signal,
      });
      if (signal.aborted || result.kind === 'aborted') return;
      const shown = result.kind === 'read' ? await contentOf(file, result.bytes) : null;
      if (signal.aborted) return;
      let problem: ScriptFileProblem | null = null;
      if (result.kind === 'too-large') problem = 'too-large';
      else if (result.kind !== 'read') problem = 'unreadable';
      else if (shown === null) problem = 'invalid';
      setRow(id, { ...idle, shown, problem });
      patchState(store, { announcement: shown ? 'shown' : null });
    }

    async function press(file: ScriptFile, action: ScriptFileAction): Promise<void> {
      const id = file.artifact_id;
      if (accessOf(file) !== 'open' || store.rows()[id]?.busy || !store._actionWait.ready()) return;
      const controller = new AbortController();
      store._presses.add(controller);
      const shown = store.rows()[id]?.shown ?? null;
      const idle = { action, busy: false, shown, problem: null, error: null };
      setRow(id, { ...idle, busy: true });
      patchState(store, { announcement: 'preparing', rechecked: null });
      try {
        await follow(file, action, controller.signal);
      } catch (cause) {
        if (controller.signal.aborted) return;
        patchState(store, { announcement: null });
        if (!isApiRequestError(cause)) {
          setRow(id, idle);
          throw cause;
        }
        store._actionWait.start(cause.error.retryAfterSeconds);
        setRow(id, { ...idle, error: cause.error });
      } finally {
        store._presses.delete(controller);
      }
    }

    return {
      connect: signalMethod<ScriptFilesScope>((scope) => {
        abortPresses();
        patchState(store, { scope, rows: {}, announcement: null, rechecked: null });
      }),
      reload(): void {
        if (store._listWait.ready()) store._list.reload();
      },
      /** Reads the list again for one file that waits for its scan. */
      recheck(id: string): void {
        if (!store._listWait.ready() || store.loading()) return;
        patchState(store, { announcement: null, rechecked: id });
        store._list.reload();
      },
      press,
      /** Drops what was shown, so the content does not stay in the page. */
      hide(id: string): void {
        const row = store.rows()[id];
        if (row && !row.busy) setRow(id, { ...row, shown: null, problem: null, error: null });
        patchState(store, { announcement: null });
      },
      /** The browser could not draw the bytes it was given. */
      broken(id: string): void {
        const row = store.rows()[id];
        if (row) setRow(id, { ...row, shown: null, problem: 'invalid' });
      },
      retry(file: ScriptFile): void {
        const row = store.rows()[file.artifact_id];
        if (row) void press(file, row.action);
      },
      abortPresses,
    };
  }),
  withHooks((store) => ({
    onDestroy(): void {
      store.abortPresses();
      store._listWait.clear();
      store._actionWait.clear();
    },
  })),
);
