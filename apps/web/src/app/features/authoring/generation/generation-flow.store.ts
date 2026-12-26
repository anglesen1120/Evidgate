// The generation input flow: requirement (checklist) or 1-10 selected checklist items (test
// cases) -> intake -> estimate -> explicit confirmation -> create. An estimate and a
// confirmation belong to exactly one input signature; any edit drops both. One idempotency
// key lives per confirmed intent and is reused while the outcome is unknown.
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
import type { CreateIntakeRequest, GenerationCreateResponse } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { abortableDelay } from '../../../shared/time/abortable-delay';
import { count, normalized } from '../ai-settings/ai-settings.model';
import {
  CLEARED_INPUT,
  CLEARED_PREP,
  EMPTY_STATE,
  type FlowConfig,
  type FlowState,
} from './generation-flow.state';
import {
  blockingOf,
  contentSignature,
  displayCostMicro,
  estimateBlocking,
  generationRequest,
  hasIntakeSource,
  inputBlocking,
  inputSignature,
  MAX_REQUIREMENTS,
  MAX_TEST_CASE_ITEMS,
  type Blocking,
  type DocumentSource,
  type GenerationInput,
  type OutputKind,
} from './generation-models';
import {
  profileIssue,
  RUN_NOTE_LIMIT,
  type ProfileCatalogue,
  type ProfileChoice,
} from './generation-profile';
import {
  withRequirementPicks,
  type PickedRequirement,
  type RequirementPicksState,
} from './generation-requirements.feature';

export const INTAKE_POLL_MS = 2_000;
export const INTAKE_POLL_MAX = 30;

export const GenerationFlowStore = signalStore(
  withState(EMPTY_STATE),
  withRequirementPicks(),
  withProps(() => ({
    data: inject(AuthoringGenerationDataService),
    io: {
      epoch: 0,
      prepareAbort: new AbortController(),
      createAbort: new AbortController(),
      intakeIntent: new KeyedIntent(),
      createIntent: new KeyedIntent(),
      createWait: createRetryAfterWait(),
    },
  })),
  withComputed((store) => {
    const goneIndex = computed(() => {
      const gone = new Set(store.moved().flatMap((row) => (row.to === null ? [row.id] : [])));
      const index = store.requirements().findIndex((pick) => gone.has(pick.id));
      return index === -1 ? null : index;
    });
    const input = computed<GenerationInput>(() => ({
      requirement: store.requirement(),
      document: store.document(),
      attachmentPending: store.attachmentPending(),
      featureNodeId: store.featureNodeId(),
      outputKind: store.outputKind(),
      selectedItemIds: store.selectedItemIds(),
      requirementIds: store.requirements().map((pick) => pick.id),
      goneRequirementIndex: goneIndex(),
      roleProfile: store.profile()?.ref ?? null,
      runNote: store.profile() === null ? '' : normalized(store.runNote()),
    }));
    const issue = computed(() =>
      profileIssue(store.profile(), store.outputKind(), store.catalogue()),
    );
    const noteLength = computed(() => count(store.runNote()));
    const noteTooLong = computed(() => store.profile() !== null && noteLength() > RUN_NOTE_LIMIT);
    /** A choice or note the user must correct first; nothing is substituted or cut for them. */
    const selectionBlocked = computed(() => issue() !== null || noteTooLong());
    const signature = computed(() => inputSignature(input()));
    const estimateForInput = computed(() =>
      store.estimateSignature() === signature() ? store.estimate() : null,
    );
    const blocking = computed<Blocking | null>(() => {
      if (!store.canGenerate()) {
        return { kind: 'missing_generate_permission', code: null, retryAfterSeconds: null };
      }
      if (store.narrow()) return { kind: 'narrow_read_only', code: null, retryAfterSeconds: null };
      const inputIssue = inputBlocking(input());
      if (inputIssue !== null) return inputIssue;
      const refusal = store.refusal();
      if (refusal !== null && refusal.signature === signature()) return refusal.blocking;
      const estimate = estimateForInput();
      return estimate === null ? null : estimateBlocking(estimate);
    });
    const readyBase = () =>
      blocking() === null &&
      estimateForInput() !== null &&
      !selectionBlocked() &&
      !store.preparing() &&
      !store.submitting();
    return {
      input,
      signature,
      estimateForInput,
      profileIssue: issue,
      noteLength,
      noteTooLong,
      selectionBlocked,
      costMicro: computed(() => {
        const estimate = estimateForInput();
        return estimate === null ? null : displayCostMicro(estimate);
      }),
      cacheHit: computed(() => estimateForInput()?.cache_hit === true),
      generationId: computed(() => store.submission()?.generation_id ?? null),
      blocking,
      canConfirm: computed(() => readyBase() && store.confirmedSignature() !== signature()),
      canCreate: computed(
        () =>
          readyBase() &&
          store.submission() === null &&
          store.confirmedSignature() === signature() &&
          store.io.createWait.ready(),
      ),
    };
  }),
  withMethods((store) => {
    const stale = (epoch: number, signal: AbortSignal): boolean =>
      epoch !== store.io.epoch || signal.aborted;

    function abortInFlight(): void {
      store.io.prepareAbort.abort();
      store.io.prepareAbort = new AbortController();
      store.io.createAbort.abort();
      store.io.createAbort = new AbortController();
      store.io.createWait.clear();
      store.io.epoch += 1;
    }

    function dropPrepared(): void {
      if (store.submitting()) return;
      abortInFlight();
      patchState(store, CLEARED_PREP);
    }

    function setRefusal(signature: string, blocking: Blocking): void {
      patchState(store, {
        refusal: { signature, blocking },
        estimate: null,
        estimateSignature: null,
      });
    }

    function edit(changes: Partial<FlowState & RequirementPicksState>): void {
      if (store.submitting()) return;
      abortInFlight();
      patchState(store, { ...CLEARED_PREP, ...changes });
    }

    /** Why an uploaded document cannot be opened as this input, or null when it can. */
    function documentRefusal(artifactId: string, nodeId: string): Blocking | null {
      const failed = store.extraction();
      if (failed?.artifactId === artifactId) {
        return { kind: 'intake_rejected', code: failed.code, retryAfterSeconds: null };
      }
      const known = store.documentIntake();
      return known?.artifactId === artifactId && known.nodeId !== nodeId
        ? { kind: 'feature_node_mismatch', code: null, retryAfterSeconds: null }
        : null;
    }

    async function createInput(
      projectId: string,
      input: GenerationInput,
      nodeId: string,
      signal: AbortSignal,
    ): Promise<{ readonly intakeId: string; readonly state: string }> {
      const source = input.document;
      const known = store.documentIntake();
      if (source !== null && known?.artifactId === source.artifactId) {
        return { intakeId: known.intakeId, state: 'received' };
      }
      const body: CreateIntakeRequest =
        source === null
          ? { kind: 'text', feature_node_id: nodeId, text: input.requirement }
          : { kind: source.kind, feature_node_id: nodeId, artifact_id: source.artifactId };
      const key = store.io.intakeIntent.keyFor({ projectId, body });
      const created = await store.data.createIntake(projectId, body, key, signal);
      return { intakeId: created.intake_id, state: created.state };
    }

    async function ensureIntake(
      projectId: string,
      input: GenerationInput,
      signature: string,
      epoch: number,
      signal: AbortSignal,
    ): Promise<string | null | undefined> {
      if (input.outputKind !== 'checklist' || !hasIntakeSource(input)) return null;
      const source = contentSignature(input);
      const cachedId = store.intakeId();
      if (cachedId !== null && store.intakeSignature() === source) return cachedId;
      const nodeId = input.featureNodeId ?? '';
      const artifactId = input.document?.artifactId;
      const refused = artifactId === undefined ? null : documentRefusal(artifactId, nodeId);
      if (refused !== null) {
        setRefusal(signature, refused);
        return undefined;
      }
      try {
        const created = await createInput(projectId, input, nodeId, signal);
        if (stale(epoch, signal)) return undefined;
        store.io.intakeIntent.settle(null);
        if (artifactId !== undefined) {
          const documentIntake = { artifactId, nodeId, intakeId: created.intakeId };
          patchState(store, { documentIntake });
        }
        let state: string = created.state;
        let failureCode: string | null = null;
        for (let n = 0; n < INTAKE_POLL_MAX && state !== 'ready' && state !== 'rejected'; n += 1) {
          if (!(await abortableDelay(INTAKE_POLL_MS, signal))) return undefined;
          const status = await store.data.getIntake(projectId, created.intakeId, signal);
          if (stale(epoch, signal)) return undefined;
          state = status.state;
          failureCode = status.failure_code ?? null;
        }
        if (state === 'ready') {
          patchState(store, { intakeId: created.intakeId, intakeSignature: source });
          return created.intakeId;
        }
        if (state === 'rejected' && artifactId !== undefined) {
          patchState(store, { extraction: { artifactId, code: failureCode } });
        }
        setRefusal(signature, {
          kind: state === 'rejected' ? 'intake_rejected' : 'intake_unreadable',
          code: state === 'rejected' ? failureCode : null,
          retryAfterSeconds: null,
        });
        return undefined;
      } catch (error) {
        if (stale(epoch, signal) || !isApiRequestError(error)) return undefined;
        store.io.intakeIntent.settle(error.error);
        setRefusal(signature, blockingOf(error.error));
        return undefined;
      }
    }

    async function runEstimate(
      projectId: string,
      input: GenerationInput,
      intakeId: string | null,
      signature: string,
      epoch: number,
      signal: AbortSignal,
    ): Promise<void> {
      try {
        const body = generationRequest(input, intakeId ?? undefined);
        const estimate = await store.data.estimate(projectId, body, signal);
        if (stale(epoch, signal)) return;
        patchState(store, { estimate, estimateSignature: signature });
      } catch (error) {
        if (stale(epoch, signal)) return;
        if (!isApiRequestError(error)) throw error;
        setRefusal(signature, blockingOf(error.error, 'estimate_unreadable'));
      }
    }

    async function prepare(): Promise<void> {
      const projectId = store.projectId();
      if (projectId === null || store.preparing() || store.submitting()) return;
      // Estimating the same input again must not end the server's wait; an edit does.
      if (!store.io.createWait.ready()) return;
      const input = store.input();
      if (!store.canGenerate()) return;
      if (store.narrow() || inputBlocking(input) !== null || store.selectionBlocked()) return;
      dropPrepared();
      const epoch = store.io.epoch;
      const signal = store.io.prepareAbort.signal;
      const signature = store.signature();
      patchState(store, { preparing: true });
      const intakeId = await ensureIntake(projectId, input, signature, epoch, signal);
      if (intakeId !== undefined) {
        await runEstimate(projectId, input, intakeId, signature, epoch, signal);
      }
      if (epoch === store.io.epoch) patchState(store, { preparing: false });
    }

    /** Re-reads the picked requirements; false, with the reason on screen, stops the send. */
    async function picksUnchanged(
      projectId: string,
      epoch: number,
      signal: AbortSignal,
    ): Promise<boolean> {
      try {
        const moved = await store.rereadPicks(projectId, signal);
        if (stale(epoch, signal)) return false;
        if (moved.length === 0) return true;
        patchState(store, { submitting: false, confirmedSignature: null });
      } catch (error) {
        if (stale(epoch, signal)) return false;
        if (!isApiRequestError(error)) throw error;
        const retryable = error.error.retryable;
        if (retryable) store.io.createWait.start(error.error.retryAfterSeconds);
        // A failed read refuses nothing: the confirmation stands only for a retry.
        const confirmed = retryable ? {} : { confirmedSignature: null };
        patchState(store, { submitting: false, lastError: error.error, ...confirmed });
      }
      return false;
    }

    async function submit(): Promise<GenerationCreateResponse | null> {
      if (!store.canCreate() || store.submitting()) return null;
      const projectId = store.projectId();
      if (projectId === null) return null;
      const input = store.input();
      const signature = store.signature();
      const reads = input.outputKind === 'checklist' && input.requirementIds.length > 0;
      // A replayed key answers with the first run, so a moved requirement needs a new one.
      const key = store.io.createIntent.keyFor({
        projectId,
        signature,
        intakeId: store.intakeId(),
        versions: reads ? store.requirements().map((pick) => pick.versionNo) : [],
      });
      const epoch = store.io.epoch;
      store.io.createAbort.abort();
      store.io.createAbort = new AbortController();
      const signal = store.io.createAbort.signal;
      patchState(store, {
        submitting: true,
        lastError: null,
        refusal: null,
        submission: null,
        moved: [],
      });
      if (reads && !(await picksUnchanged(projectId, epoch, signal))) return null;
      try {
        const body = generationRequest(input, store.intakeId() ?? undefined);
        const receipt = await store.data.create(projectId, body, key, signal);
        if (stale(epoch, signal)) return null;
        store.io.createIntent.settle(null);
        // The note belongs to the run the server just accepted.
        patchState(store, { submitting: false, submission: receipt, runNote: '' });
        return receipt;
      } catch (error) {
        if (stale(epoch, signal)) return null;
        if (!isApiRequestError(error)) throw error;
        store.io.createIntent.settle(error.error);
        if (error.error.retryable) {
          store.io.createWait.start(error.error.retryAfterSeconds);
          patchState(store, { submitting: false, lastError: error.error });
          return null;
        }
        patchState(store, {
          submitting: false,
          confirmedSignature: null,
          refusal: { signature, blocking: blockingOf(error.error) },
        });
        return null;
      }
    }

    function pickRequirement(pick: PickedRequirement): void {
      const picked = store.requirements();
      if (picked.length >= MAX_REQUIREMENTS || picked.some((row) => row.id === pick.id)) return;
      const node = store.featureNodeId() === null ? pick.featureNodeId : null;
      edit({
        requirements: [...picked, pick],
        moved: [],
        outputKind: 'checklist',
        ...(node === null ? {} : { featureNodeId: node, intakeId: null, intakeSignature: null }),
      });
    }

    return {
      configure(options: FlowConfig): void {
        const previous = store.projectId();
        const projectId = options.projectId;
        if (projectId !== undefined && previous !== null && projectId !== previous) {
          abortInFlight();
          store.abortLink();
          store.io.intakeIntent.settle(null);
          store.io.createIntent.settle(null);
          patchState(store, CLEARED_INPUT);
        }
        patchState(store, {
          ...(projectId === undefined ? {} : { projectId }),
          ...(options.locale === undefined ? {} : { locale: options.locale }),
          ...(options.canGenerate === undefined ? {} : { canGenerate: options.canGenerate }),
          ...(options.narrow === undefined ? {} : { narrow: options.narrow }),
        });
      },
      setRequirement(text: string): void {
        edit({ requirement: text, intakeId: null, intakeSignature: null });
      },
      /** What the attachment currently adds to the input; reported by its store. */
      setAttachment(pending: boolean, document: DocumentSource | null): void {
        if (
          pending === store.attachmentPending() &&
          document?.artifactId === store.document()?.artifactId
        ) {
          return;
        }
        // Kept even while a create runs: a settled attachment does not report again.
        patchState(store, { attachmentPending: pending, document });
        // Test cases read no attachment, so their estimate and confirmation stand.
        if (store.outputKind() === 'checklist') edit({ intakeId: null, intakeSignature: null });
      },
      setFeatureNode(featureNodeId: string | null): void {
        edit({ featureNodeId, intakeId: null, intakeSignature: null });
      },
      setOutputKind(outputKind: OutputKind): void {
        edit({ outputKind, intakeId: null, intakeSignature: null });
      },
      toggleItem(itemId: string): void {
        const selected = store.selectedItemIds();
        if (store.submitting()) return;
        if (selected.includes(itemId)) {
          edit({ selectedItemIds: selected.filter((id) => id !== itemId) });
          return;
        }
        if (selected.length >= MAX_TEST_CASE_ITEMS) return;
        edit({ selectedItemIds: [...selected, itemId] });
      },
      setProfile(profile: ProfileChoice | null): void {
        edit({ profile });
      },
      setRunNote(runNote: string): void {
        edit({ runNote });
      },
      /** Adds one saved requirement; the feature node follows the first one when none is chosen. */
      pickRequirement,
      removeRequirement(id: string): void {
        edit({
          requirements: store.requirements().filter((pick) => pick.id !== id),
          moved: store.moved().filter((row) => row.id !== id),
        });
      },
      /** Chooses the requirement a link named, once it is read; an unknown id chooses nothing. */
      async linkRequirement(id: string): Promise<void> {
        const pick = await store.readLinked(id);
        if (pick !== null) pickRequirement(pick);
      },
      /** What the selector last read; it can invalidate the choice but never changes it. */
      setCatalogue(catalogue: ProfileCatalogue): void {
        patchState(store, { catalogue });
      },
      prepare,
      confirm(): boolean {
        if (!store.canConfirm()) return false;
        patchState(store, { confirmedSignature: store.signature() });
        return true;
      },
      withdrawConfirmation(): void {
        if (store.submitting()) return;
        patchState(store, { confirmedSignature: null });
      },
      submit,
      reset(): void {
        abortInFlight();
        store.abortLink();
        store.io.intakeIntent.settle(null);
        store.io.createIntent.settle(null);
        patchState(store, CLEARED_INPUT);
      },
      dispose(): void {
        abortInFlight();
        store.abortLink();
        store.io.intakeIntent.settle(null);
        store.io.createIntent.settle(null);
        patchState(store, { preparing: false, submitting: false });
      },
    };
  }),
  withHooks({
    onDestroy: (store) => store.dispose(),
  }),
);
