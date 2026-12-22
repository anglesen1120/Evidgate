import { computed, inject, resource } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RequirementVersionDto } from '@evidgate/sdk';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import { KeyedIntent } from './requirements-intent';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { advanceWindow, keysetWindow } from './requirements-window';
import { REQUIREMENTS_PAGE_SIZE } from './requirements.model';
import { RequirementsStore } from './requirements.store';

const versionKey = (row: RequirementVersionDto): string => row.version_id;

/** The version history of the open requirement, read only while the History tab is shown. */
export const RequirementHistoryStore = signalStore(
  withState({
    loadingMore: false,
    moreError: null as ApiError | null,
    restoring: false,
    restoreFailure: null as ApiError | null,
    restoredVersionNo: null as number | null,
  }),
  withProps(() => ({
    data: inject(RequirementsDataService),
    route: inject(RequirementsRoute),
    editor: inject(RequirementEditorStore),
    list: inject(RequirementsStore),
    viewport: inject(NarrowMutationPolicy),
    cap: inject(RETAINED_ROWS_CAP),
    intent: new KeyedIntent(),
  })),
  withProps((store) => {
    const target = computed(() => {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      return scope && id && store.route.mode() === 'selected' && store.route.panel() === 'history'
        ? { scope, id }
        : undefined;
    });
    const first = resource({
      params: target,
      loader: ({ params, abortSignal }) =>
        store.data.listRequirementVersions(
          params.scope.projectId,
          params.id,
          { limit: REQUIREMENTS_PAGE_SIZE },
          abortSignal,
        ),
    });
    const window = keysetWindow({
      key: computed(() => {
        const current = target();
        return current
          ? `${current.scope.orgId}/${current.scope.projectId}/${current.id}`
          : undefined;
      }),
      first: computed(() => (first.hasValue() ? first.value() : undefined)),
      cap: store.cap,
    });
    return { first, window };
  }),
  withComputed((store) => ({
    versions: computed(() => store.window().rows),
    hasMore: computed(() => store.window().nextCursor !== null),
    capped: computed(() => store.window().capped),
    status: computed(() => {
      if (!store.first.isLoading() && !store.first.error() && !store.first.hasValue())
        return 'idle' as const;
      if (store.first.error() && store.window().rows.length === 0) return 'error' as const;
      return store.first.isLoading() && store.window().rows.length === 0
        ? ('loading' as const)
        : ('ready' as const);
    }),
    error: computed<ApiError | null>(() => {
      const failure = store.first.error();
      return isApiRequestError(failure) ? failure.error : null;
    }),
    readStale: computed(() => !!store.first.error() && store.window().rows.length > 0),
    // A restore replaces the head, so unsaved edits or a removed requirement must block it.
    canRestore: computed(
      () =>
        store.route.canWrite() &&
        store.viewport.canMutate() &&
        !store.restoring() &&
        !!store.editor.base() &&
        !store.editor.removed() &&
        !store.editor.dirty() &&
        !store.editor.busy(),
    ),
  })),
  withMethods((store) => ({
    reload(): void {
      store.first.reload();
    },
    async loadMore(): Promise<void> {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      const current = store.window();
      const cursor = current.nextCursor;
      if (!scope || !id || cursor === null || store.loadingMore() || store.first.isLoading())
        return;
      patchState(store, { loadingMore: true, moreError: null });
      try {
        const page = await store.data.listRequirementVersions(scope.projectId, id, {
          cursor,
          limit: REQUIREMENTS_PAGE_SIZE,
        });
        if (store.window() !== current) return;
        const step = advanceWindow(current, cursor, page, versionKey, store.cap);
        if (step.outcome === 'refused') patchState(store, { moreError: step.error });
        else store.window.set(step.window);
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        if (store.window() === current) patchState(store, { moreError: error.error });
      } finally {
        patchState(store, { loadingMore: false });
      }
    },
    /** Restores an older version as a new head version; the head etag is re-read after any outcome. */
    async restore(versionId: string, reason: string): Promise<boolean> {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      const base = store.editor.base();
      if (!scope || !id || !base || reason.trim() === '') return false;
      if (!store.route.canWrite() || !store.viewport.allowsMutation()) return false;
      if (
        store.restoring() ||
        store.editor.removed() ||
        store.editor.dirty() ||
        store.editor.busy()
      )
        return false;
      patchState(store, { restoring: true, restoreFailure: null, restoredVersionNo: null });
      try {
        const body = { version_id: versionId, reason };
        const key = store.intent.keyFor({ scope, id, etag: base.etag, body });
        const written = await store.data.restoreRequirement(
          scope.projectId,
          id,
          body,
          base.etag,
          key,
        );
        store.intent.settle(null);
        patchState(store, { restoredVersionNo: written.version_no });
        store.editor.head.reload();
        store.first.reload();
        store.list.noteChanged();
        return true;
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        store.intent.settle(error.error);
        patchState(store, { restoreFailure: error.error });
        if (error.error.kind === 'precondition_failed') store.editor.head.reload();
        return false;
      } finally {
        patchState(store, { restoring: false });
      }
    },
  })),
);
