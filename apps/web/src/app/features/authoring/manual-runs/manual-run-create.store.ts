// Starting a manual run: the draft form, the optional reference checks, the chosen-cases picker
// and the one submit intent (one Idempotency-Key per body, reused only for an identical retry).
// Values live in memory only; nothing is shown created before the server's 201.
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
import type { CreateManualRunRequest } from '@evidgate/sdk';

import { AuthoringReadsService } from '../../../core/data/authoring-reads.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import {
  CASE_PAGE_LIMIT,
  clearedField,
  createCreateIo,
  EMPTY_CREATE_STATE,
  refusalFailure,
  refusalFields,
  SEARCH_DEBOUNCE_MS,
  uncheckedId,
  validateCreate,
  type CreateDraft,
  type CreatePrefill,
  type CreateRefusalPlace,
  type CreateResult,
  type CreateSelection,
  type CreateState,
  type FieldErrors,
} from './manual-run-create.model';
import {
  CASE_SELECT_MAX,
  environmentCheckOf,
  isUnknownOutcome,
  isUuid,
  REF_IDLE,
  releaseCheckOf,
  type RefCheck,
} from './manual-run.model';

export const ManualRunCreateStore = signalStore(
  withState<CreateState>(EMPTY_CREATE_STATE),
  withProps(() => ({
    data: inject(ManualRunsDataService),
    releases: inject(ReleasesDataService),
    requirements: inject(RequirementsDataService),
    reads: inject(AuthoringReadsService),
    session: inject(SessionStore),
    io: createCreateIo(),
  })),
  withComputed((store) => ({
    busy: computed(() => store.submitState() === 'sending'),
    trimmedQuery: computed(() => store.caseQuery().trim()),
    releaseUnchecked: computed(() =>
      uncheckedId(
        store.draft().releaseId,
        store.releaseCheck().kind,
        store.fieldErrors().releaseId,
      ),
    ),
    environmentUnchecked: computed(() =>
      uncheckedId(
        store.draft().environmentId,
        store.environmentCheck().kind,
        store.fieldErrors().environmentId,
      ),
    ),
  })),
  withMethods((store) => {
    function noteEdit(place?: CreateRefusalPlace): void {
      if (store.submitState() === 'unknown') {
        store.io.intent.settle(null);
        patchState(store, { submitState: 'idle', mustCheckList: true });
        return;
      }
      const failure = store.failure();
      if (
        failure !== null &&
        failure.kind === 'refused' &&
        (place === undefined || failure.place === place)
      ) {
        store.io.intent.settle(null);
        patchState(store, { failure: null });
      }
    }

    function cancelCaseSearch(): void {
      clearTimeout(store.io.caseTimer ?? undefined);
      store.io.caseTimer = null;
      store.io.caseAbort?.abort();
      store.io.caseAbort = null;
    }

    async function readCases(append: boolean): Promise<void> {
      const projectId = store.projectId();
      if (projectId === null) return;
      cancelCaseSearch();
      const abort = new AbortController();
      store.io.caseAbort = abort;
      const { signal } = abort;
      const query = store.trimmedQuery();
      const cursor = append ? store.io.caseCursor : null;
      if (!append) store.io.caseCursor = null;
      patchState(store, { caseStatus: 'loading', caseError: null });
      try {
        const page = await store.reads.listManualCases(
          projectId,
          {
            state: 'approved',
            limit: CASE_PAGE_LIMIT,
            ...(query === '' ? {} : { q: query }),
            ...(cursor === null ? {} : { cursor }),
          },
          signal,
        );
        if (signal.aborted) return;
        store.io.caseCursor = page.next_cursor;
        const known = new Set(append ? store.caseItems().map((item) => item.case_id) : []);
        const fresh = page.items.filter((item) => !known.has(item.case_id));
        patchState(store, {
          caseItems: append ? [...store.caseItems(), ...fresh] : fresh,
          caseHasMore: page.next_cursor !== null,
          caseStatus: 'ready',
          caseError: null,
        });
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, { caseStatus: 'error', caseError: error.error });
      }
    }

    function addCases(ids: readonly string[]): void {
      const current = store.selectedCaseIds();
      const known = new Set(current);
      const next = [...current];
      let limitHit = false;
      for (const id of ids) {
        if (known.has(id)) continue;
        if (next.length >= CASE_SELECT_MAX) {
          limitHit = true;
          break;
        }
        known.add(id);
        next.push(id);
      }
      if (next.length === current.length && !limitHit) return;
      patchState(store, {
        selectedCaseIds: next,
        selectionError: limitHit ? { kind: 'case-limit', max: CASE_SELECT_MAX } : null,
      });
      noteEdit('selection');
    }

    async function prefillRequest(request: CreatePrefill): Promise<void> {
      const projectId = store.projectId();
      if (projectId === null) return;
      store.io.prefillAbort?.abort();
      const abort = new AbortController();
      store.io.prefillAbort = abort;
      const { signal } = abort;
      const nodeId = request.nodeId?.trim() || null;
      const requirementId = request.requirementId?.trim() || null;
      if (nodeId !== null) {
        patchState(store, { draft: { ...store.draft(), mode: 'feature_node' } });
        try {
          const tree = await store.reads.listTree(projectId, { node_id: nodeId }, signal);
          if (signal.aborted) return;
          const node = tree.node ?? null;
          if (node === null) {
            patchState(store, {
              prefillError: 'not-found',
              prefillPath: null,
              prefillNodeId: null,
            });
            return;
          }
          patchState(store, {
            prefillPath: [...(tree.path ?? []).map((entry) => entry.title), node.title],
            prefillNodeId: node.node_id,
            prefillRequirementId: null,
            prefillError: null,
          });
        } catch (error) {
          if (signal.aborted) return;
          if (!isApiRequestError(error)) throw error;
          const denied = ['not_found', 'forbidden', 'unauthenticated'].includes(error.error.kind);
          patchState(store, {
            prefillError: denied ? 'not-found' : 'failed',
            prefillPath: null,
            prefillNodeId: null,
          });
        }
        return;
      }
      if (requirementId === null) return;
      patchState(store, { draft: { ...store.draft(), mode: 'requirements' } });
      try {
        const head = await store.requirements.getRequirement(projectId, requirementId, signal);
        if (signal.aborted) return;
        patchState(store, {
          prefillPath: [head.view.title],
          prefillNodeId: null,
          prefillRequirementId: requirementId,
          prefillError: null,
        });
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        const denied = ['not_found', 'forbidden', 'unauthenticated'].includes(error.error.kind);
        patchState(store, {
          prefillError: denied ? 'not-found' : 'failed',
          prefillPath: null,
          prefillRequirementId: null,
        });
      }
    }

    async function checkRelease(): Promise<void> {
      const id = store.draft().releaseId.trim();
      store.io.releaseAbort?.abort();
      store.io.releaseAbort = null;
      if (id === '') {
        patchState(store, {
          releaseCheck: REF_IDLE,
          fieldErrors: clearedField(store.fieldErrors(), 'releaseId'),
        });
        return;
      }
      if (!isUuid(id)) {
        patchState(store, {
          releaseCheck: REF_IDLE,
          fieldErrors: { ...store.fieldErrors(), releaseId: 'format' },
        });
        return;
      }
      patchState(store, {
        releaseCheck: { kind: 'checking' },
        fieldErrors: clearedField(store.fieldErrors(), 'releaseId'),
      });
      const abort = new AbortController();
      store.io.releaseAbort = abort;
      try {
        const release = await store.releases.get(id);
        if (abort.signal.aborted || store.draft().releaseId.trim() !== id) return;
        patchState(store, {
          releaseCheck: releaseCheckOf({ name: release.name, state: release.state }, null),
        });
      } catch (error) {
        if (abort.signal.aborted || store.draft().releaseId.trim() !== id) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, { releaseCheck: releaseCheckOf(null, error.error) });
      }
    }

    async function checkEnvironment(): Promise<void> {
      const id = store.draft().environmentId.trim();
      store.io.envAbort?.abort();
      store.io.envAbort = null;
      if (id === '') {
        patchState(store, {
          environmentCheck: REF_IDLE,
          fieldErrors: clearedField(store.fieldErrors(), 'environmentId'),
        });
        return;
      }
      if (!isUuid(id)) {
        patchState(store, {
          environmentCheck: REF_IDLE,
          fieldErrors: { ...store.fieldErrors(), environmentId: 'format' },
        });
        return;
      }
      patchState(store, {
        environmentCheck: { kind: 'checking' },
        fieldErrors: clearedField(store.fieldErrors(), 'environmentId'),
      });
      const abort = new AbortController();
      store.io.envAbort = abort;
      const { signal } = abort;
      try {
        const revision = await store.data.getEnvironmentRevision(id, signal);
        if (signal.aborted || store.draft().environmentId.trim() !== id) return;
        patchState(store, { environmentCheck: environmentCheckOf(revision, null) });
      } catch (error) {
        if (signal.aborted || store.draft().environmentId.trim() !== id) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, { environmentCheck: environmentCheckOf(null, error.error) });
      }
    }

    async function send(
      projectId: string,
      body: CreateManualRunRequest,
    ): Promise<CreateResult | null> {
      const key = store.io.intent.keyFor(body);
      store.io.submitAbort?.abort();
      const abort = new AbortController();
      store.io.submitAbort = abort;
      patchState(store, { submitState: 'sending', failure: null, mustCheckList: false });
      try {
        const created = await store.data.create(projectId, body, key, abort.signal);
        if (abort.signal.aborted) return null;
        store.io.intent.settle(null);
        patchState(store, { submitState: 'idle', failure: null });
        return {
          runId: created.run_id,
          caseCount: created.cases.length,
          excluded: created.excluded,
          state: created.state,
          cases: created.cases.map((item) => ({
            runCaseId: item.run_case_id,
            position: item.position,
          })),
        };
      } catch (error) {
        if (abort.signal.aborted) return null;
        if (!isApiRequestError(error)) throw error;
        return settleRefusal(error.error);
      }
    }

    function settleRefusal(apiError: ApiError): null {
      if (isUnknownOutcome(apiError)) {
        patchState(store, {
          submitState: 'unknown',
          failure: { kind: 'unknown', place: 'form', error: apiError },
        });
        return null;
      }
      store.io.intent.settle(apiError);
      const failure = refusalFailure(apiError);
      patchState(store, {
        submitState: 'idle',
        failure,
        fieldErrors: refusalFields(store.fieldErrors(), failure.place),
      });
      return null;
    }

    return {
      /** Starts a create form for one project, or resets everything for `null`. */
      open(projectId: string | null): void {
        store.io.submitAbort?.abort();
        store.io.submitAbort = null;
        cancelCaseSearch();
        store.io.prefillAbort?.abort();
        store.io.releaseAbort?.abort();
        store.io.envAbort?.abort();
        store.io.intent.settle(null);
        store.io.caseCursor = null;
        patchState(store, { ...EMPTY_CREATE_STATE, projectId });
      },

      /** Updates the draft; resets the check of a changed reference id and its refusal. */
      patch(partial: Partial<CreateDraft>): void {
        const previous = store.draft();
        const draft: CreateDraft = { ...previous, ...partial };
        const errors: { -readonly [K in keyof FieldErrors]: FieldErrors[K] } = {
          ...store.fieldErrors(),
        };
        let releaseReset: RefCheck | undefined;
        let environmentReset: RefCheck | undefined;
        if (partial.name !== undefined && errors.name !== undefined) delete errors.name;
        if (partial.buildLabel !== undefined && errors.buildLabel !== undefined)
          delete errors.buildLabel;
        if (
          partial.environmentId !== undefined &&
          partial.environmentId !== previous.environmentId
        ) {
          store.io.envAbort?.abort();
          if (errors.environmentId !== undefined) delete errors.environmentId;
          environmentReset = REF_IDLE;
        }
        if (partial.releaseId !== undefined && partial.releaseId !== previous.releaseId) {
          store.io.releaseAbort?.abort();
          if (errors.releaseId !== undefined) delete errors.releaseId;
          releaseReset = REF_IDLE;
        }
        const modeChanged = partial.mode !== undefined && partial.mode !== previous.mode;
        patchState(store, {
          draft,
          fieldErrors: errors,
          ...(environmentReset === undefined ? {} : { environmentCheck: environmentReset }),
          ...(releaseReset === undefined ? {} : { releaseCheck: releaseReset }),
          ...(modeChanged ? { selectionError: null } : {}),
        });
        noteEdit(
          partial.name !== undefined
            ? 'name'
            : partial.buildLabel !== undefined
              ? 'buildLabel'
              : partial.environmentId !== undefined
                ? 'environment'
                : partial.releaseId !== undefined
                  ? 'release'
                  : modeChanged
                    ? 'selection'
                    : 'form',
        );
      },

      /** Changes the chosen-case search term and re-reads after a short pause. */
      setQuery(query: string): void {
        patchState(store, { caseQuery: query });
        clearTimeout(store.io.caseTimer ?? undefined);
        store.io.caseTimer = setTimeout(() => {
          store.io.caseTimer = null;
          void readCases(false);
        }, SEARCH_DEBOUNCE_MS);
      },

      async loadCases(): Promise<void> {
        await readCases(false);
      },

      async loadMore(): Promise<void> {
        if (store.caseStatus() === 'loading' || !store.caseHasMore()) return;
        await readCases(true);
      },

      toggleCase(id: string, on: boolean): void {
        if (on) {
          addCases([id]);
          return;
        }
        const next = store.selectedCaseIds().filter((entry) => entry !== id);
        patchState(store, {
          selectedCaseIds: next,
          ...(store.selectionError()?.kind === 'case-limit' ? { selectionError: null } : {}),
        });
        noteEdit('selection');
      },

      selectShown(): void {
        addCases(store.caseItems().map((item) => item.case_id));
      },

      clearCases(): void {
        patchState(store, { selectedCaseIds: [], selectionError: null });
        noteEdit('selection');
      },

      /** The node or requirement picker changed: clears its error and treats it as an edit. */
      selectionChanged(): void {
        patchState(store, { selectionError: null });
        noteEdit('selection');
      },

      prefill(request: CreatePrefill): Promise<void> {
        return prefillRequest(request);
      },

      checkRelease,
      checkEnvironment,

      async submit(selection: CreateSelection): Promise<CreateResult | null> {
        const projectId = store.projectId();
        if (projectId === null || store.submitState() === 'sending') return null;
        const validation = validateCreate(store.draft(), selection, store.selectedCaseIds());
        patchState(store, {
          fieldErrors: validation.fieldErrors,
          selectionError: validation.selectionProblem,
          failure: null,
        });
        if (validation.body === null) return null;
        const body = validation.body;
        if (
          body.environment_revision_id !== undefined &&
          store.environmentCheck().kind === 'idle'
        ) {
          void checkEnvironment();
          return null;
        }
        if (body.release_id !== undefined && store.releaseCheck().kind === 'idle') {
          void checkRelease();
          return null;
        }
        return send(projectId, body);
      },
    };
  }),
  withHooks((store) => {
    let unregister: (() => void) | undefined;
    return {
      onInit: () => {
        unregister = store.session.onSessionEnd(() => store.open(null));
      },
      onDestroy: () => {
        unregister?.();
        store.open(null);
      },
    };
  }),
);
