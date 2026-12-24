import { computed, inject, linkedSignal, resource } from '@angular/core';
import {
  patchState,
  signalMethod,
  signalStore,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type {
  CaseImportMappingDto,
  CaseImportMappingListResponse,
  ResolveCaseImportMappingRequest,
} from '@evidgate/sdk';

import {
  CaseImportMappingsDataService,
  classifyMappingRefusal,
  type MappingRefusal,
} from '../../../core/data/case-import-mappings-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';

/** The contract lists one state per read, so there is no combined "all unresolved" view. */
export const MAPPING_STATES = [
  'unmapped',
  'conflicted',
  'mapped',
] as const satisfies readonly CaseImportMappingDto['state'][];
export type MappingState = (typeof MAPPING_STATES)[number];

export function mappingStateOf(value: string | null | undefined): MappingState {
  return MAPPING_STATES.find((state) => state === value) ?? 'unmapped';
}

export interface MappingScope {
  readonly projectId: string | null;
  readonly state: MappingState;
}

export type ResolveOutcome =
  | { readonly ok: true; readonly mapping: CaseImportMappingDto }
  | { readonly ok: false; readonly refusal: MappingRefusal; readonly error: ApiError };

interface CaseMappingState {
  readonly projectId: string | null;
  readonly state: MappingState;
  readonly pageSize: number;
  readonly submitting: boolean;
}

const INITIAL_STATE: CaseMappingState = {
  projectId: null,
  state: 'unmapped',
  pageSize: 20,
  submitting: false,
};

export const CaseMappingStore = signalStore(
  withState(INITIAL_STATE),
  withProps(() => ({
    data: inject(CaseImportMappingsDataService),
    retryWait: createRetryAfterWait(),
    intent: new KeyedIntent(),
  })),
  withProps((store) => {
    const scope = computed(() => `${store.projectId()}|${store.state()}|${store.pageSize()}`);
    // The cursors that led to this page; another scope starts from the first one.
    const cursors = linkedSignal({ source: scope, computation: (): readonly string[] => [] });
    const list = resource({
      params: () => {
        const projectId = store.projectId();
        return projectId === null
          ? undefined
          : { projectId, state: store.state(), limit: store.pageSize(), cursor: cursors().at(-1) };
      },
      loader: async ({ params: { projectId, cursor, ...query }, abortSignal }) => {
        try {
          return await store.data.list(
            projectId,
            cursor === undefined ? query : { ...query, cursor },
            abortSignal,
          );
        } catch (cause) {
          if (isApiRequestError(cause)) store.retryWait.start(cause.error.retryAfterSeconds);
          throw cause;
        }
      },
    });
    // The rows stay while the next page of the same scope loads, so the pager keeps focus.
    const shown = linkedSignal<
      { scope: string; page: CaseImportMappingListResponse | undefined; pending: boolean },
      CaseImportMappingListResponse | undefined
    >({
      source: () => ({
        scope: scope(),
        page: list.hasValue() ? list.value() : undefined,
        pending: list.isLoading(),
      }),
      computation: (next, previous) =>
        next.page ??
        (next.pending && previous?.source.scope === next.scope ? previous.value : undefined),
    });
    const loadError = computed(() => {
      const failure = list.error();
      return isApiRequestError(failure) ? failure.error : null;
    });
    return {
      cursors,
      list,
      loadError,
      rows: computed(() => shown()?.items ?? []),
      nextCursor: computed(() => shown()?.next_cursor ?? null),
      loading: computed(() => list.isLoading()),
      status: computed(() =>
        list.status() === 'error' ? 'error' : shown() === undefined ? 'loading' : 'ready',
      ),
      page: computed(() => cursors().length + 1),
      retryEligible: computed(() => (loadError()?.retryable ?? false) && store.retryWait.ready()),
    };
  }),
  withMethods((store) => ({
    connect: signalMethod<MappingScope>((scope) => patchState(store, scope)),
    setPageSize(pageSize: number): void {
      patchState(store, { pageSize });
    },
    reload(): void {
      store.list.reload();
    },
    nextPage(): void {
      const cursor = store.nextCursor();
      if (cursor === null || store.loading()) return;
      store.cursors.update((seen) => [...seen, cursor]);
    },
    previousPage(): void {
      if (store.loading()) return;
      store.cursors.update((seen) => seen.slice(0, -1));
    },
    /** `null` while another decision is still pending, so one press sends one request. */
    async resolve(
      mappingId: string,
      body: ResolveCaseImportMappingRequest,
    ): Promise<ResolveOutcome | null> {
      if (store.submitting()) return null;
      patchState(store, { submitting: true });
      const idempotencyKey = store.intent.keyFor({ mappingId, body });
      try {
        const mapping = await store.data.resolve(mappingId, body, { idempotencyKey });
        store.intent.settle(null);
        store.list.reload();
        return { ok: true, mapping };
      } catch (cause) {
        if (!isApiRequestError(cause)) throw cause;
        const refusal = classifyMappingRefusal(cause.error);
        // An unconfirmed decision is resent under the same key, whatever the error says about retrying.
        if (refusal !== 'unconfirmed') store.intent.settle(cause.error);
        // These say the screen is behind the server: read the current rows again.
        if (['conflict', 'case_not_found', 'mapping_gone'].includes(refusal)) store.list.reload();
        return { ok: false, refusal, error: cause.error };
      } finally {
        patchState(store, { submitting: false });
      }
    },
  })),
);
