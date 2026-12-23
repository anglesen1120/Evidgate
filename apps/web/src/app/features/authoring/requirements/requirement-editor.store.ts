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
import { KeyedIntent } from '../../../core/http/keyed-intent';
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
  type RequirementScope,
} from './requirements.model';
import { RequirementLeaveState } from './requirement-editor-leave';
import { RequirementsStore } from './requirements.store';
import { targetOutcome } from './requirements-outcome';
import {
  clearEditedFieldErrors,
  requirementFieldErrors,
  type RequirementFieldErrors,
} from './requirement-form';

interface Conflict {
  readonly current: RequirementHead | null;
}
interface EditorOutcome {
  readonly failure: ApiError | null;
  readonly conflict: Conflict | null;
  readonly savedVersionNo: number | null;
  readonly fieldErrors: RequirementFieldErrors;
}
const EMPTY_OUTCOME: EditorOutcome = {
  failure: null,
  conflict: null,
  savedVersionNo: null,
  fieldErrors: {},
};
const REFUSED: RequirementSaveResult = { kind: 'refused' };

/** Keeps edits made while a save was in flight; only fields still equal to the sent value advance. */
function rebaseDraft(
  current: RequirementDraft,
  submitted: RequirementDraft,
  next: RequirementDraft,
): RequirementDraft {
  return {
    kind: current.kind !== submitted.kind ? current.kind : next.kind,
    title: current.title !== submitted.title ? current.title : next.title,
    body: current.body !== submitted.body ? current.body : next.body,
    external_ref:
      current.external_ref !== submitted.external_ref ? current.external_ref : next.external_ref,
    feature_node_id:
      current.feature_node_id !== submitted.feature_node_id
        ? current.feature_node_id
        : next.feature_node_id,
    parent_requirement_id:
      current.parent_requirement_id !== submitted.parent_requirement_id
        ? current.parent_requirement_id
        : next.parent_requirement_id,
    reason: current.reason !== submitted.reason ? current.reason : next.reason,
  };
}

/** The open requirement: its head, the unsaved draft and the write outcome. A 412 keeps the draft. */
export const RequirementEditorStore = signalStore(
  withState({ saving: false, retryAfter: null as number | null }),
  withProps(() => ({
    data: inject(RequirementsDataService),
    route: inject(RequirementsRoute),
    list: inject(RequirementsStore),
    viewport: inject(NarrowMutationPolicy),
    retryWait: createRetryAfterWait(),
    intent: new KeyedIntent(),
  })),
  withProps((store) => {
    const targetKey = computed<string | undefined>(() => {
      const scope = store.route.scope();
      if (!scope) return undefined;
      const base = `${scope.orgId}/${scope.projectId}`;
      const mode = store.route.mode();
      if (mode === 'new') return `${base}/new:${store.route.parentId() ?? ''}`;
      if (mode === 'selected') {
        const id = store.route.requirementId();
        return id ? `${base}/${id}` : undefined;
      }
      return `${base}`;
    });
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
    return { targetKey, target, head };
  }),
  withProps((store) => {
    // A failed refresh keeps the head already on screen for the same requirement.
    const base = linkedSignal<
      { key: string | undefined; value: RequirementHead | undefined },
      RequirementHead | undefined
    >({
      source: () => ({
        key: store.targetKey(),
        value: store.head.hasValue() ? store.head.value() : undefined,
      }),
      computation: (source, previous) =>
        source.key === undefined
          ? undefined
          : (source.value ?? (source.key === previous?.source.key ? previous?.value : undefined)),
    });
    const baseline = computed(() => {
      const current = base();
      return current ? requirementDraft(current.view) : undefined;
    });
    const origin = computed(() =>
      store.route.mode() === 'new'
        ? requirementDraft(undefined, store.route.parentId())
        : baseline(),
    );
    let carryDraft: {
      key: string;
      submitted: RequirementDraft;
      current: RequirementDraft;
    } | null = null;
    let replaceDraftFor: string | undefined;
    // A same-requirement refresh rebases onto the previous baseline, so typed fields stay.
    const draft = linkedSignal<
      { key: string | undefined; origin: RequirementDraft | undefined },
      RequirementDraft | undefined
    >({
      source: () => ({ key: store.targetKey(), origin: origin() }),
      computation: (next, previous) => {
        if (replaceDraftFor === next.key && next.origin) {
          replaceDraftFor = undefined;
          return next.origin;
        }
        if (carryDraft && carryDraft.key === next.key && next.origin) {
          const carried = carryDraft;
          carryDraft = null;
          return rebaseDraft(carried.current, carried.submitted, next.origin);
        }
        if (
          previous &&
          previous.source.key === next.key &&
          previous.source.origin &&
          previous.value &&
          next.origin
        )
          return rebaseDraft(previous.value, previous.source.origin, next.origin);
        return next.origin;
      },
    });
    // The version a create just wrote belongs to the created requirement the visitor lands on.
    let carry: { key: string; versionNo: number } | null = null;
    const outcome = targetOutcome<EditorOutcome>({
      key: store.targetKey,
      empty: EMPTY_OUTCOME,
      arrive: (key) => {
        if (!carry || carry.key !== key) return null;
        const seed = { ...EMPTY_OUTCOME, savedVersionNo: carry.versionNo };
        carry = null;
        return seed;
      },
    });
    const carryCreated = (
      key: string,
      versionNo: number,
      submitted: RequirementDraft,
      current: RequirementDraft,
    ): void => {
      carry = { key, versionNo };
      carryDraft = { key, submitted, current };
    };
    const markDraftReplace = (key: string | undefined): void => {
      replaceDraftFor = key;
    };
    return { base, baseline, draft, outcome, carryCreated, markDraftReplace };
  }),
  withComputed((store) => {
    const failure = computed(() => store.outcome.state().failure);
    const waiting = computed(() => !store.retryWait.ready());
    return {
      failure,
      conflict: computed(() => store.outcome.state().conflict),
      savedVersionNo: computed(() => store.outcome.state().savedVersionNo),
      fieldErrors: computed<RequirementFieldErrors>(() => store.outcome.state().fieldErrors),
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
      busy: computed(() => store.saving()),
      /** False while a server Retry-After wait is still running; Save waits instead of sending. */
      waiting,
      retryAfterSeconds: computed<number | null>(() => (waiting() ? store.retryAfter() : null)),
    };
  }),
  withComputed((store) => ({
    /** Edits are accepted while a save is in flight so typing is not dropped by its re-read. */
    editable: computed(
      () =>
        store.canWrite() &&
        store.viewport.canMutate() &&
        !store.removed() &&
        !store.head.isLoading() &&
        store.conflict() === null &&
        (store.route.mode() === 'new' || !!store.base()),
    ),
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
    function refuse(key: string | undefined, error: unknown): RequirementSaveResult {
      if (!isApiRequestError(error)) throw error;
      store.intent.settle(error.error);
      const applied = store.outcome.patch(key, {
        failure: error.error,
        conflict: error instanceof RequirementConflict ? { current: error.current } : null,
        fieldErrors: requirementFieldErrors(error.error),
      });
      if (applied && (error.error.kind === 'unavailable' || error.error.kind === 'rate_limited')) {
        store.retryWait.start(error.error.retryAfterSeconds);
        patchState(store, { retryAfter: error.error.retryAfterSeconds });
      }
      return REFUSED;
    }
    /** Re-reads the head of the requirement this write was for, never of another open one. */
    async function reread(
      key: string | undefined,
      projectId: string,
      id: string,
      submitted: RequirementDraft,
    ): Promise<void> {
      try {
        const fresh = await store.data.getRequirement(projectId, id);
        if (store.targetKey() !== key) return;
        const current = store.draft();
        store.head.set(fresh);
        const next = store.baseline();
        if (current && next) store.draft.set(rebaseDraft(current, submitted, next));
      } catch {
        if (store.targetKey() === key) store.head.reload();
      }
    }
    async function updateExisting(
      key: string,
      scope: RequirementScope,
      draft: RequirementDraft,
    ): Promise<RequirementSaveResult> {
      const current = store.base();
      const id = store.route.requirementId();
      if (!current || !id) return REFUSED;
      const patch = requirementPatch(draft, current.view);
      if (Object.keys(patch).length === 0) return { kind: 'unchanged' };
      const body = { ...patch, ...(draft.reason ? { reason: draft.reason } : {}) };
      const intentKey = store.intent.keyFor({ scope, id, etag: current.etag, body });
      const written = await store.data.updateRequirement(
        scope.projectId,
        id,
        body,
        current.etag,
        intentKey,
      );
      store.intent.settle(null);
      if (store.targetKey() !== key) {
        store.list.noteChanged();
        return { kind: 'abandoned' };
      }
      store.outcome.patch(key, { savedVersionNo: written.version_no });
      await reread(key, scope.projectId, id, draft);
      store.list.noteChanged();
      return { kind: 'saved', versionNo: written.version_no };
    }
    return {
      edit(change: Partial<RequirementDraft>): void {
        const draft = store.draft();
        if (!draft || !store.editable()) return;
        store.draft.set({ ...draft, ...change });
        store.outcome.patch(store.targetKey(), {
          savedVersionNo: null,
          failure: store.retryWait.ready() ? null : store.failure(),
          fieldErrors: clearEditedFieldErrors(store.fieldErrors(), draft, change),
        });
      },
      discardDraft(): void {
        store.draft.set(
          store.route.mode() === 'new'
            ? requirementDraft(undefined, store.route.parentId())
            : store.baseline(),
        );
        store.outcome.patch(store.targetKey(), {
          failure: null,
          conflict: null,
          fieldErrors: {},
        });
      },
      closeConflict(): void {
        store.outcome.patch(store.targetKey(), { conflict: null });
      },
      /** Replaces the draft with the head the refusal carried; the visitor chose to drop their edits. */
      useLatest(): void {
        const key = store.targetKey();
        const current = store.conflict()?.current;
        store.outcome.patch(key, {
          conflict: null,
          failure: null,
          savedVersionNo: null,
          fieldErrors: {},
        });
        if (current) {
          store.head.set(current);
          store.draft.set(store.baseline() ?? requirementDraft(current.view));
        } else {
          store.markDraftReplace(key);
          store.head.reload();
        }
      },
      async save(): Promise<RequirementSaveResult> {
        const key = store.targetKey();
        const scope = store.route.scope();
        const mode = store.route.mode();
        const draft = store.draft();
        if (!key || !scope || !draft) return REFUSED;
        if (
          !store.route.canWrite() ||
          !store.viewport.allowsMutation() ||
          store.busy() ||
          store.removed() ||
          store.conflict() !== null
        )
          return REFUSED;
        if (!store.retryWait.ready())
          return {
            kind: 'waiting',
            retryAfterSeconds: store.retryAfterSeconds() ?? 0,
          };
        patchState(store, { saving: true });
        store.outcome.patch(key, { failure: null, savedVersionNo: null, fieldErrors: {} });
        try {
          if (mode === 'new') {
            const body = requirementCreate(draft);
            const intentKey = store.intent.keyFor({ scope, body });
            const created = await store.data.createRequirement(scope.projectId, body, intentKey);
            store.intent.settle(null);
            store.list.noteChanged();
            if (store.targetKey() !== key) return { kind: 'abandoned' };
            store.carryCreated(
              `${scope.orgId}/${scope.projectId}/${created.requirement_id}`,
              created.version_no,
              draft,
              store.draft() ?? draft,
            );
            store.outcome.patch(key, { savedVersionNo: created.version_no });
            return {
              kind: 'created',
              requirementId: created.requirement_id,
              versionNo: created.version_no,
            };
          }
          return await updateExisting(key, scope, draft);
        } catch (error) {
          return refuse(key, error);
        } finally {
          patchState(store, { saving: false });
        }
      },
    };
  }),
  withHooks((store) => {
    const leave = inject(RequirementLeaveState);
    return {
      // The draft lives as long as this store, so the leave prompt is held by the same object
      // that is handed to onDestroy, not by the component showing it.
      onInit() {
        leave.attach(store);
      },
      onDestroy() {
        store.retryWait.clear();
        leave.detach(store);
      },
    };
  }),
);
