import { computed, inject, resource } from '@angular/core';
import { signalStore, withComputed, withMethods, withProps } from '@ngrx/signals';
import type { RequirementVersionDto } from '@evidgate/sdk';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { advanceWindow, keysetWindow } from './requirements-window';
import { REQUIREMENTS_PAGE_SIZE } from './requirements.model';
import { RequirementsStore } from './requirements.store';
import { targetOutcome } from './requirements-outcome';

const versionKey = (row: RequirementVersionDto): string => row.version_id;

interface HistoryOutcome {
  readonly loadingMore: boolean;
  readonly moreError: ApiError | null;
  readonly restoring: boolean;
  readonly restoreFailure: ApiError | null;
  readonly restoredVersionNo: number | null;
}
const EMPTY_OUTCOME: HistoryOutcome = {
  loadingMore: false,
  moreError: null,
  restoring: false,
  restoreFailure: null,
  restoredVersionNo: null,
};

/** The version history of the open requirement, read only while the History tab is shown. */
export const RequirementHistoryStore = signalStore(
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
    const requirementKey = computed<string | undefined>(() => {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      return scope && id && store.route.mode() === 'selected'
        ? `${scope.orgId}/${scope.projectId}/${id}`
        : undefined;
    });
    const outcome = targetOutcome<HistoryOutcome>({
      key: requirementKey,
      empty: EMPTY_OUTCOME,
    });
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
      key: requirementKey,
      first: computed(() => (first.hasValue() ? first.value() : undefined)),
      cap: store.cap,
    });
    return {
      requirementKey,
      outcome,
      loadingMore: computed(() => outcome.state().loadingMore),
      moreError: computed(() => outcome.state().moreError),
      restoring: computed(() => outcome.state().restoring),
      restoreFailure: computed(() => outcome.state().restoreFailure),
      restoredVersionNo: computed(() => outcome.state().restoredVersionNo),
      first,
      window,
    };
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
      const key = store.requirementKey();
      const scope = store.route.scope();
      const id = store.route.requirementId();
      const current = store.window();
      const cursor = current.nextCursor;
      if (
        !key ||
        !scope ||
        !id ||
        cursor === null ||
        store.loadingMore() ||
        store.first.isLoading()
      )
        return;
      store.outcome.patch(key, { loadingMore: true, moreError: null });
      try {
        const page = await store.data.listRequirementVersions(scope.projectId, id, {
          cursor,
          limit: REQUIREMENTS_PAGE_SIZE,
        });
        if (store.requirementKey() !== key || store.window() !== current) return;
        const step = advanceWindow(current, cursor, page, versionKey, store.cap);
        if (step.outcome === 'refused') store.outcome.patch(key, { moreError: step.error });
        else store.window.set(step.window);
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        if (store.requirementKey() === key && store.window() === current)
          store.outcome.patch(key, { moreError: error.error });
      } finally {
        store.outcome.patch(key, { loadingMore: false });
      }
    },
    /** Dismisses the restore refusal; the next refusal carries a new object so it is shown again. */
    dismissRestoreFailure(): void {
      store.outcome.patch(store.requirementKey(), { restoreFailure: null });
    },
    /** Restores an older version as a new head version; the head etag is re-read after any outcome. */
    async restore(versionId: string, reason: string): Promise<boolean> {
      const key = store.requirementKey();
      const scope = store.route.scope();
      const id = store.route.requirementId();
      const base = store.editor.base();
      if (!key || !scope || !id || !base || reason.trim() === '') return false;
      if (!store.route.canWrite() || !store.viewport.allowsMutation()) return false;
      if (
        store.restoring() ||
        store.editor.removed() ||
        store.editor.dirty() ||
        store.editor.busy()
      )
        return false;
      store.outcome.patch(key, {
        restoring: true,
        restoreFailure: null,
        restoredVersionNo: null,
      });
      try {
        const body = { version_id: versionId, reason };
        const intentKey = store.intent.keyFor({ scope, id, etag: base.etag, body });
        const written = await store.data.restoreRequirement(
          scope.projectId,
          id,
          body,
          base.etag,
          intentKey,
        );
        store.intent.settle(null);
        store.list.noteChanged();
        if (store.requirementKey() !== key) return true;
        store.outcome.patch(key, { restoredVersionNo: written.version_no });
        store.editor.head.reload();
        store.first.reload();
        return true;
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        store.intent.settle(error.error);
        if (store.requirementKey() !== key) return false;
        // A fresh object per refusal: a second 412 on the same reason is a new outcome.
        store.outcome.patch(key, { restoreFailure: { ...error.error } });
        if (error.error.kind === 'precondition_failed') store.editor.head.reload();
        return false;
      } finally {
        store.outcome.patch(key, { restoring: false });
      }
    },
  })),
);
