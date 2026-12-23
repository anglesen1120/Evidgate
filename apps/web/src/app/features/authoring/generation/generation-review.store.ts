// Review and accept for one succeeded generation. The store reads the drafts named by the
// detail's `output_refs` (checklist items or manual test cases), marks each one ready,
// read-failed or version-moved, and accepts exactly the chosen ready drafts with the detail's
// ETag as `If-Match`. A 412 accepts nothing, keeps the selection and offers an explicit reload.
// Accepting publishes a new version, so `accepted_refs` are matched to drafts by entity only.
import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type {
  GenerationAcceptedRef,
  GenerationAcceptedRefInput,
  GenerationDetailDto,
  GenerationOutputRef,
  ManualCaseStepDto,
} from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { ApiRequestError, isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { blockingOf, type Blocking } from './generation-models';
import { readCaseDrafts, readChecklistDrafts, type MutableDraft } from './generation-review-reads';

export type DraftReadiness =
  'pending' | 'ready' | 'read_failed' | 'version_moved' | 'accepted' | 'not_draft';

export interface ReviewDraft {
  readonly key: string;
  readonly entityKind: GenerationOutputRef['entity_kind'];
  readonly entityId: string;
  readonly versionNo: number;
  readonly versionId: string;
  readonly priorityFlagged: boolean;
  readonly readiness: DraftReadiness;
  readonly title: string | null;
  readonly priority: 'critical' | 'high' | 'medium' | 'low' | null;
  /** Manual case code; null for checklist items. */
  readonly code: string | null;
  /** Checklist item description; null for cases. */
  readonly description: string | null;
  readonly precondition: string | null;
  readonly steps: readonly ManualCaseStepDto[];
}

export interface ReviewConfig {
  readonly canWrite?: boolean;
  readonly narrow?: boolean;
}

interface ReviewState {
  readonly projectId: string | null;
  readonly runId: string | null;
  readonly detail: GenerationDetailDto | null;
  readonly etag: string | null;
  readonly drafts: readonly ReviewDraft[];
  readonly selectedKeys: readonly string[];
  readonly loading: boolean;
  readonly accepting: boolean;
  readonly accepted: readonly GenerationAcceptedRef[] | null;
  readonly acceptedRequestCount: number;
  readonly stale: boolean;
  readonly conflict: boolean;
  readonly acceptError: ApiError | null;
  readonly refusal: Blocking | null;
  readonly canWrite: boolean;
  readonly narrow: boolean;
}

const EMPTY_STATE: ReviewState = {
  projectId: null,
  runId: null,
  detail: null,
  etag: null,
  drafts: [],
  selectedKeys: [],
  loading: false,
  accepting: false,
  accepted: null,
  acceptedRequestCount: 0,
  stale: false,
  conflict: false,
  acceptError: null,
  refusal: null,
  canWrite: false,
  narrow: false,
};

/** Stable selection key of one draft ref. */
export function draftKey(kind: GenerationOutputRef['entity_kind'], id: string): string {
  return `${kind}:${id}`;
}

function acceptedMatch(
  ref: GenerationOutputRef,
  accepted: readonly GenerationAcceptedRef[],
): boolean {
  return accepted.some(
    (item) => item.entity_kind === ref.entity_kind && item.entity_id === ref.entity_id,
  );
}

function baseDraft(
  ref: GenerationOutputRef,
  accepted: readonly GenerationAcceptedRef[],
): MutableDraft {
  const readiness: DraftReadiness = acceptedMatch(ref, accepted)
    ? 'accepted'
    : ref.state !== 'draft'
      ? 'not_draft'
      : 'pending';
  return {
    key: draftKey(ref.entity_kind, ref.entity_id),
    entityKind: ref.entity_kind,
    entityId: ref.entity_id,
    versionNo: ref.version_no,
    versionId: ref.version_id,
    priorityFlagged: ref.priority_flagged,
    readiness,
    title: null,
    priority: null,
    code: null,
    description: null,
    precondition: null,
    steps: [],
  };
}

function sourceKey(
  projectId: string,
  runId: string,
  detail: GenerationDetailDto,
  etag: string | null,
): string {
  return JSON.stringify([
    projectId,
    runId,
    etag,
    detail.output_refs.map((ref) => [
      ref.entity_kind,
      ref.entity_id,
      ref.version_id,
      ref.version_no,
      ref.state,
    ]),
    detail.accepted_refs.map((ref) => [ref.entity_kind, ref.entity_id, ref.version_no]),
  ]);
}

export const GenerationReviewStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(AuthoringGenerationDataService),
    io: {
      epoch: 0,
      loadAbort: new AbortController(),
      acceptAbort: new AbortController(),
      acceptIntent: new KeyedIntent(),
      sourceKey: '',
      /** The refused accept that started the running wait; shown again after a reload. */
      waitError: null as ApiError | null,
    },
    /** Server `Retry-After` of the last refused accept. */
    wait: createRetryAfterWait(),
  })),
  withComputed((store) => {
    const readyDrafts = computed(() =>
      store.drafts().filter((draft) => draft.readiness === 'ready'),
    );
    const acceptRefs = computed<readonly GenerationAcceptedRefInput[]>(() => {
      const selected = new Set(store.selectedKeys());
      return readyDrafts()
        .filter((draft) => selected.has(draft.key))
        .map((draft) => ({
          entity_kind: draft.entityKind,
          entity_id: draft.entityId,
          version_no: draft.versionNo,
        }));
    });
    const blocking = computed<Blocking | null>(() => {
      if (!store.canWrite()) {
        return { kind: 'missing_write_permission', code: null, retryAfterSeconds: null };
      }
      if (store.narrow()) return { kind: 'narrow_read_only', code: null, retryAfterSeconds: null };
      return store.refusal();
    });
    return {
      readyDrafts,
      acceptRefs,
      blocking,
      waiting: computed(() => !store.wait.ready()),
      canAccept: computed(
        () =>
          blocking() === null &&
          store.wait.ready() &&
          !store.accepting() &&
          !store.loading() &&
          !store.stale() &&
          store.etag() !== null &&
          acceptRefs().length > 0,
      ),
      partial: computed(() => {
        const accepted = store.accepted();
        return accepted !== null && accepted.length < store.acceptedRequestCount();
      }),
    };
  }),
  withMethods((store) => {
    const stale = (epoch: number, signal: AbortSignal): boolean =>
      epoch !== store.io.epoch || signal.aborted;

    function abortReads(): AbortController {
      store.io.epoch += 1;
      store.io.loadAbort.abort();
      store.io.loadAbort = new AbortController();
      store.io.acceptAbort.abort();
      store.io.acceptAbort = new AbortController();
      // The aborted accept never settles, so its busy state ends here.
      patchState(store, { accepting: false });
      return store.io.loadAbort;
    }

    async function readDrafts(epoch: number, signal: AbortSignal): Promise<void> {
      const projectId = store.projectId();
      const detail = store.detail();
      if (projectId === null || detail === null) return;
      const drafts: MutableDraft[] = detail.output_refs.map((ref) =>
        baseDraft(ref, detail.accepted_refs),
      );
      patchState(store, { drafts, loading: true });
      try {
        const generationId = detail.generation_id;
        await readChecklistDrafts(store.data, projectId, drafts, 'pending', signal, generationId);
        await readChecklistDrafts(store.data, projectId, drafts, 'accepted', signal, generationId);
        await readCaseDrafts(store.data, projectId, drafts, signal);
      } catch {
        if (stale(epoch, signal)) return;
        for (const draft of drafts) {
          if (draft.readiness === 'pending') draft.readiness = 'read_failed';
        }
      }
      if (stale(epoch, signal)) return;
      const ready = new Set(drafts.filter((d) => d.readiness === 'ready').map((d) => d.key));
      patchState(store, {
        drafts: [...drafts],
        loading: false,
        selectedKeys: store.selectedKeys().filter((key) => ready.has(key)),
      });
    }

    function refusalFor(error: ApiError): Blocking {
      if (error.kind === 'forbidden') {
        return { kind: 'missing_write_permission', code: error.code, retryAfterSeconds: null };
      }
      return blockingOf(error);
    }

    function commitAccepted(
      accepted: readonly GenerationAcceptedRef[],
      requestCount: number,
    ): void {
      const acceptedKeys = new Set(
        accepted.map((item) => draftKey(item.entity_kind, item.entity_id)),
      );
      const drafts = store
        .drafts()
        .map((draft) =>
          acceptedKeys.has(draft.key) ? { ...draft, readiness: 'accepted' as const } : draft,
        );
      patchState(store, {
        accepting: false,
        drafts,
        accepted,
        acceptedRequestCount: requestCount,
        selectedKeys: store.selectedKeys().filter((key) => !acceptedKeys.has(key)),
      });
    }

    function refuseAccept(error: ApiRequestError): null {
      store.io.acceptIntent.settle(error.error);
      if (error.error.kind === 'precondition_failed') {
        patchState(store, {
          accepting: false,
          stale: true,
          conflict: true,
          acceptError: error.error,
        });
        return null;
      }
      if (error.error.kind === 'rate_limited' || error.error.kind === 'unavailable') {
        store.wait.start(error.error.retryAfterSeconds);
        store.io.waitError = error.error;
      }
      patchState(store, {
        accepting: false,
        acceptError: error.error,
        refusal: error.error.retryable ? null : refusalFor(error.error),
      });
      return null;
    }

    return {
      configure(options: ReviewConfig): void {
        patchState(store, {
          ...(options.canWrite === undefined ? {} : { canWrite: options.canWrite }),
          ...(options.narrow === undefined ? {} : { narrow: options.narrow }),
        });
      },
      setRun(
        projectId: string,
        runId: string,
        detail: GenerationDetailDto,
        etag: string | null,
      ): void {
        const key = sourceKey(projectId, runId, detail, etag);
        if (key === store.io.sourceKey) return;
        const sameRun = store.projectId() === projectId && store.runId() === runId;
        store.io.sourceKey = key;
        const controller = abortReads();
        const epoch = store.io.epoch;
        if (!sameRun) store.wait.clear();
        patchState(store, {
          projectId,
          runId,
          detail,
          etag,
          loading: true,
          stale: false,
          conflict: false,
          acceptError: store.wait.ready() ? null : store.io.waitError,
          refusal: null,
          drafts: [],
          ...(sameRun ? {} : { selectedKeys: [], accepted: null, acceptedRequestCount: 0 }),
        });
        void readDrafts(epoch, controller.signal);
      },
      async reload(): Promise<void> {
        const projectId = store.projectId();
        const runId = store.runId();
        if (projectId === null || runId === null) return;
        const controller = abortReads();
        const epoch = store.io.epoch;
        store.io.sourceKey = '';
        patchState(store, {
          loading: true,
          stale: false,
          conflict: false,
          acceptError: store.wait.ready() ? null : store.io.waitError,
          refusal: null,
          accepted: null,
          acceptedRequestCount: 0,
        });
        try {
          const read = await store.data.read(projectId, runId, controller.signal);
          if (stale(epoch, controller.signal)) return;
          patchState(store, { detail: read.detail, etag: read.etag });
          store.io.sourceKey = sourceKey(projectId, runId, read.detail, read.etag);
          await readDrafts(epoch, controller.signal);
        } catch (error) {
          if (stale(epoch, controller.signal)) return;
          if (!isApiRequestError(error)) throw error;
          patchState(store, { loading: false, stale: true, acceptError: error.error });
        }
      },
      toggle(key: string): void {
        if (store.accepting()) return;
        const draft = store.drafts().find((item) => item.key === key);
        if (draft === undefined || draft.readiness !== 'ready') return;
        const selected = store.selectedKeys();
        patchState(store, {
          selectedKeys: selected.includes(key)
            ? selected.filter((item) => item !== key)
            : [...selected, key],
          refusal: null,
        });
      },
      selectAllReady(): void {
        if (store.accepting()) return;
        patchState(store, {
          selectedKeys: store.readyDrafts().map((draft) => draft.key),
          refusal: null,
        });
      },
      clearSelection(): void {
        if (store.accepting()) return;
        patchState(store, { selectedKeys: [] });
      },
      /** Forgets the run: once another run or none is open, nothing of it may be shown or accepted. */
      reset(): void {
        abortReads();
        store.wait.clear();
        store.io.sourceKey = '';
        store.io.acceptIntent.settle(null);
        patchState(store, { ...EMPTY_STATE, canWrite: store.canWrite(), narrow: store.narrow() });
      },
      async accept(): Promise<readonly GenerationAcceptedRef[] | null> {
        if (!store.canAccept()) {
          if (!store.canWrite()) {
            patchState(store, {
              refusal: { kind: 'missing_write_permission', code: null, retryAfterSeconds: null },
            });
          }
          return null;
        }
        const projectId = store.projectId() ?? '';
        const runId = store.runId() ?? '';
        const etag = store.etag() ?? '';
        const refs = store.acceptRefs();
        const key = store.io.acceptIntent.keyFor({ projectId, runId, etag, refs });
        const epoch = store.io.epoch;
        store.io.acceptAbort.abort();
        store.io.acceptAbort = new AbortController();
        const signal = store.io.acceptAbort.signal;
        patchState(store, { accepting: true, acceptError: null, refusal: null, accepted: null });
        try {
          const answer = await store.data.accept(
            projectId,
            runId,
            { refs: [...refs] },
            etag,
            key,
            signal,
          );
          if (stale(epoch, signal)) return null;
          store.io.acceptIntent.settle(null);
          commitAccepted(answer.accepted, refs.length);
          return answer.accepted;
        } catch (error) {
          if (stale(epoch, signal)) return null;
          if (!isApiRequestError(error)) throw error;
          return refuseAccept(error);
        }
      },
      dispose(): void {
        abortReads();
        store.wait.clear();
        store.io.acceptIntent.settle(null);
        patchState(store, { loading: false });
      },
    };
  }),
  withHooks({
    onDestroy: (store) => store.dispose(),
  }),
);
