import { computed, inject, linkedSignal, resource } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { KeyedIntent } from './requirements-intent';
import {
  RequirementConflict,
  RequirementsDataService,
  type RequirementHead,
} from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import {
  requirementCreate,
  requirementDraft,
  requirementPatch,
  type RequirementDraft,
  type RequirementSaveResult,
} from './requirements.model';
import { RequirementsStore } from './requirements.store';

interface Conflict {
  readonly current: RequirementHead | null;
}
const REFUSED: RequirementSaveResult = { kind: 'refused' };

/** The open requirement: its head, the unsaved draft and the write outcome. A 412 keeps the draft. */
export const RequirementEditorStore = signalStore(
  withState({
    saving: false,
    deleting: false,
    failure: null as ApiError | null,
    conflict: null as Conflict | null,
    savedVersionNo: null as number | null,
  }),
  withProps(() => ({
    data: inject(RequirementsDataService),
    route: inject(RequirementsRoute),
    list: inject(RequirementsStore),
    viewport: inject(NarrowMutationPolicy),
    retryWait: createRetryAfterWait(),
    intent: new KeyedIntent(),
  })),
  withProps((store) => {
    const target = computed(() => {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      return scope && id && store.route.mode() === 'selected' ? { scope, id } : undefined;
    });
    const head = resource({
      params: target,
      loader: ({ params, abortSignal }) =>
        store.data.getRequirement(params.scope.projectId, params.id, abortSignal),
    });
    // A failed refresh keeps the head already on screen for the same requirement.
    const base = linkedSignal<
      { id: string | undefined; value: RequirementHead | undefined },
      RequirementHead | undefined
    >({
      source: () => ({ id: target()?.id, value: head.hasValue() ? head.value() : undefined }),
      computation: (source, previous) =>
        source.id === undefined
          ? undefined
          : (source.value ?? (source.id === previous?.source.id ? previous?.value : undefined)),
    });
    const baseline = computed(() => {
      const current = base();
      return current ? requirementDraft(current.view) : undefined;
    });
    const draft = linkedSignal<RequirementDraft | undefined>(() =>
      store.route.mode() === 'new'
        ? requirementDraft(undefined, store.route.parentId())
        : baseline(),
    );
    return { head, base, baseline, draft };
  }),
  withComputed((store) => ({
    removed: computed(() => !!store.base()?.view.deleted_at),
    dirty: computed(() => {
      const draft = store.draft();
      const origin =
        store.route.mode() === 'new'
          ? requirementDraft(undefined, store.route.parentId())
          : store.baseline();
      return !!draft && !!origin && JSON.stringify(draft) !== JSON.stringify(origin);
    }),
    status: computed(() => {
      if (store.route.mode() === 'new') return 'ready' as const;
      if (store.base()) return 'ready' as const;
      if (store.head.error()) return 'error' as const;
      return store.head.isLoading() ? ('loading' as const) : ('idle' as const);
    }),
    loadError: computed<ApiError | null>(() => {
      const failure = store.head.error();
      return isApiRequestError(failure) ? failure.error : null;
    }),
    readStale: computed(() => !!store.head.error() && !!store.base()),
    canWrite: computed(() => store.route.canWrite()),
    busy: computed(() => store.saving() || store.deleting()),
  })),
  withComputed((store) => ({
    // Permission, a live requirement, the desktop width and no write in flight, all rechecked per call.
    canEdit: computed(
      () =>
        store.canWrite() &&
        store.viewport.canMutate() &&
        !store.busy() &&
        !store.removed() &&
        !store.head.isLoading() &&
        (store.route.mode() === 'new' || !!store.base()),
    ),
  })),
  withMethods((store) => {
    function mayWrite(): boolean {
      return (
        store.route.canWrite() &&
        store.viewport.allowsMutation() &&
        !store.busy() &&
        !store.removed() &&
        store.retryWait.ready() &&
        store.conflict() === null
      );
    }
    function refuse(error: unknown): RequirementSaveResult {
      if (!isApiRequestError(error)) throw error;
      store.intent.settle(error.error);
      patchState(store, {
        failure: error.error,
        conflict: error instanceof RequirementConflict ? { current: error.current } : null,
      });
      if (error.error.kind === 'unavailable' || error.error.kind === 'rate_limited')
        store.retryWait.start(error.error.retryAfterSeconds);
      return REFUSED;
    }
    async function reread(projectId: string, id: string): Promise<void> {
      try {
        store.head.set(await store.data.getRequirement(projectId, id));
      } catch {
        store.head.reload();
      }
    }
    return {
      edit(change: Partial<RequirementDraft>): void {
        const draft = store.draft();
        if (!draft || !store.canEdit() || store.conflict() !== null) return;
        store.draft.set({ ...draft, ...change });
        patchState(store, {
          savedVersionNo: null,
          failure: store.retryWait.ready() ? null : store.failure(),
        });
      },
      discardDraft(): void {
        store.draft.set(
          store.route.mode() === 'new'
            ? requirementDraft(undefined, store.route.parentId())
            : store.baseline(),
        );
        patchState(store, { failure: null, conflict: null });
      },
      closeConflict(): void {
        patchState(store, { conflict: null });
      },
      /** Replaces the draft with the head the refusal carried; the visitor chose to drop their edits. */
      useLatest(): void {
        const current = store.conflict()?.current;
        patchState(store, { conflict: null, failure: null, savedVersionNo: null });
        if (current) store.head.set(current);
        else store.head.reload();
      },
      async save(): Promise<RequirementSaveResult> {
        const scope = store.route.scope();
        const draft = store.draft();
        if (!scope || !draft || !mayWrite()) return REFUSED;
        patchState(store, { saving: true, failure: null, savedVersionNo: null });
        try {
          if (store.route.mode() === 'new') {
            const body = requirementCreate(draft);
            const key = store.intent.keyFor({ scope, body });
            const created = await store.data.createRequirement(scope.projectId, body, key);
            store.intent.settle(null);
            store.list.noteChanged();
            return {
              kind: 'created',
              requirementId: created.requirement_id,
              versionNo: created.version_no,
            };
          }
          const current = store.base();
          const id = store.route.requirementId();
          if (!current || !id) return REFUSED;
          const patch = requirementPatch(draft, current.view);
          if (Object.keys(patch).length === 0) return { kind: 'unchanged' };
          const body = { ...patch, ...(draft.reason ? { reason: draft.reason } : {}) };
          const key = store.intent.keyFor({ scope, id, etag: current.etag, body });
          const written = await store.data.updateRequirement(
            scope.projectId,
            id,
            body,
            current.etag,
            key,
          );
          store.intent.settle(null);
          patchState(store, { savedVersionNo: written.version_no });
          await reread(scope.projectId, id);
          store.list.noteChanged();
          return { kind: 'saved', versionNo: written.version_no };
        } catch (error) {
          return refuse(error);
        } finally {
          patchState(store, { saving: false });
        }
      },
      async remove(): Promise<boolean> {
        const scope = store.route.scope();
        const current = store.base();
        const id = store.route.requirementId();
        if (!scope || !current || !id || !mayWrite()) return false;
        patchState(store, { deleting: true, failure: null });
        try {
          const key = store.intent.keyFor({ scope, id, etag: current.etag, delete: true });
          await store.data.deleteRequirement(scope.projectId, id, current.etag, key);
          store.intent.settle(null);
          await reread(scope.projectId, id);
          store.list.noteChanged();
          return true;
        } catch (error) {
          refuse(error);
          return false;
        } finally {
          patchState(store, { deleting: false });
        }
      },
    };
  }),
  withHooks((store) => ({
    onDestroy() {
      store.retryWait.clear();
    },
  })),
);
