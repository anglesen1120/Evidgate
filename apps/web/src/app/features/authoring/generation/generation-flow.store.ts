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
import type { GenerationCreateResponse, GenerationEstimateResponse } from '@evidgate/sdk';

import {
  AuthoringGenerationDataService,
  type SeedRoleProfile,
} from '../../../core/data/authoring-generation-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { clampTimerDelay } from '../../../shared/time/timer-delay';
import {
  blockingOf,
  displayCostMicro,
  estimateBlocking,
  generationRequest,
  inputBlocking,
  inputSignature,
  MAX_TEST_CASE_ITEMS,
  type Blocking,
  type GenerationInput,
  type OutputKind,
} from './generation-models';
import type { GenerationLocale } from './generation-messages';

export const INTAKE_POLL_MS = 2_000;
export const INTAKE_POLL_MAX = 30;

export interface FlowConfig {
  readonly projectId?: string;
  readonly locale?: GenerationLocale;
  readonly canGenerate?: boolean;
  readonly narrow?: boolean;
}

interface FlowState {
  readonly projectId: string | null;
  readonly locale: GenerationLocale;
  readonly canGenerate: boolean;
  readonly narrow: boolean;
  readonly requirement: string;
  readonly featureNodeId: string | null;
  readonly outputKind: OutputKind;
  readonly selectedItemIds: readonly string[];
  readonly intakeId: string | null;
  readonly intakeSignature: string | null;
  readonly estimate: GenerationEstimateResponse | null;
  readonly estimateSignature: string | null;
  readonly confirmedSignature: string | null;
  readonly roleProfile: SeedRoleProfile | null;
  readonly preparing: boolean;
  readonly submitting: boolean;
  readonly refusal: { readonly signature: string; readonly blocking: Blocking } | null;
  readonly submission: GenerationCreateResponse | null;
  readonly lastError: ApiError | null;
}

const EMPTY_STATE: FlowState = {
  projectId: null,
  locale: 'vi',
  canGenerate: true,
  narrow: false,
  requirement: '',
  featureNodeId: null,
  outputKind: 'checklist',
  selectedItemIds: [],
  intakeId: null,
  intakeSignature: null,
  estimate: null,
  estimateSignature: null,
  confirmedSignature: null,
  roleProfile: null,
  preparing: false,
  submitting: false,
  refusal: null,
  submission: null,
  lastError: null,
};

const CLEARED_PREP = {
  estimate: null,
  estimateSignature: null,
  confirmedSignature: null,
  roleProfile: null,
  refusal: null,
  lastError: null,
  preparing: false,
  submission: null,
} as const;

const CLEARED_INPUT = {
  ...CLEARED_PREP,
  requirement: '',
  featureNodeId: null,
  outputKind: 'checklist' as const,
  selectedItemIds: [],
  intakeId: null,
  intakeSignature: null,
  submitting: false,
};

function toInput(
  requirement: string,
  featureNodeId: string | null,
  outputKind: OutputKind,
  selectedItemIds: readonly string[],
): GenerationInput {
  return { requirement, featureNodeId, outputKind, selectedItemIds };
}

/** The project's TS lib is ES2022, so the executor form returns the resolvers. */
function delay(ms: number, signal: AbortSignal): Promise<boolean> {
  if (signal.aborted) return Promise.resolve(false);
  let resolve!: (value: boolean) => void;
  const promise = new Promise<boolean>((done) => {
    resolve = done;
  });
  const timer = setTimeout(() => {
    signal.removeEventListener('abort', onAbort);
    resolve(true);
  }, clampTimerDelay(ms));
  function onAbort(): void {
    clearTimeout(timer);
    resolve(false);
  }
  signal.addEventListener('abort', onAbort, { once: true });
  return promise;
}

export const GenerationFlowStore = signalStore(
  withState(EMPTY_STATE),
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
    const input = computed(() =>
      toInput(
        store.requirement(),
        store.featureNodeId(),
        store.outputKind(),
        store.selectedItemIds(),
      ),
    );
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
      store.roleProfile() !== null &&
      !store.preparing() &&
      !store.submitting();
    return {
      input,
      signature,
      estimateForInput,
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

    function edit(changes: Partial<FlowState>): void {
      if (store.submitting()) return;
      abortInFlight();
      patchState(store, { ...CLEARED_PREP, ...changes });
    }

    async function ensureIntake(
      projectId: string,
      input: GenerationInput,
      signature: string,
      epoch: number,
      signal: AbortSignal,
    ): Promise<string | null | undefined> {
      if (input.outputKind !== 'checklist') return null;
      const cachedId = store.intakeId();
      if (cachedId !== null && store.intakeSignature() === signature) return cachedId;
      const nodeId = input.featureNodeId ?? '';
      try {
        const key = store.io.intakeIntent.keyFor({
          projectId,
          featureNodeId: nodeId,
          text: input.requirement,
        });
        const created = await store.data.createIntake(
          projectId,
          { kind: 'text', feature_node_id: nodeId, text: input.requirement },
          key,
          signal,
        );
        if (stale(epoch, signal)) return undefined;
        store.io.intakeIntent.settle(null);
        let state: string = created.state;
        let failureCode: string | null = null;
        for (let n = 0; n < INTAKE_POLL_MAX && state !== 'ready' && state !== 'rejected'; n += 1) {
          if (!(await delay(INTAKE_POLL_MS, signal))) return undefined;
          const status = await store.data.getIntake(projectId, created.intake_id, signal);
          if (stale(epoch, signal)) return undefined;
          state = status.state;
          failureCode = status.failure_code ?? null;
        }
        if (state === 'ready') {
          patchState(store, { intakeId: created.intake_id, intakeSignature: signature });
          return created.intake_id;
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
        const profile = await store.data.seedRoleProfile(input.outputKind, store.locale(), signal);
        if (stale(epoch, signal)) return;
        if (profile === null) {
          setRefusal(signature, { kind: 'no_seed_profile', code: null, retryAfterSeconds: null });
          return;
        }
        patchState(store, { roleProfile: profile });
        const body = generationRequest(input, intakeId ?? undefined, profile.ref);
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
      if (store.narrow() || inputBlocking(input) !== null) return;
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

    async function submit(): Promise<GenerationCreateResponse | null> {
      if (!store.canCreate() || store.submitting()) return null;
      const projectId = store.projectId();
      const profile = store.roleProfile();
      if (projectId === null || profile === null) return null;
      const input = store.input();
      const signature = store.signature();
      const key = store.io.createIntent.keyFor({
        projectId,
        signature,
        intakeId: store.intakeId(),
      });
      const epoch = store.io.epoch;
      store.io.createAbort.abort();
      store.io.createAbort = new AbortController();
      const signal = store.io.createAbort.signal;
      patchState(store, { submitting: true, lastError: null, refusal: null, submission: null });
      try {
        const body = generationRequest(input, store.intakeId() ?? undefined, profile.ref);
        const receipt = await store.data.create(projectId, body, key, signal);
        if (stale(epoch, signal)) return null;
        store.io.createIntent.settle(null);
        patchState(store, { submitting: false, submission: receipt });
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

    return {
      configure(options: FlowConfig): void {
        const previous = store.projectId();
        const projectId = options.projectId;
        if (projectId !== undefined && previous !== null && projectId !== previous) {
          abortInFlight();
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
        store.io.intakeIntent.settle(null);
        store.io.createIntent.settle(null);
        patchState(store, CLEARED_INPUT);
      },
      dispose(): void {
        abortInFlight();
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
