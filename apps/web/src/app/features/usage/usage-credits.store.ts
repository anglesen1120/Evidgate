// The usage page's read of the org's AI credit position. A failed refresh keeps the values already
// read; a change of org or a lost grant drops them, so one org's figures never show under another.

import { computed, DestroyRef, inject, linkedSignal, resource } from '@angular/core';
import type { AiCreditView } from '@evidgate/sdk';
import { signalStore, withComputed, withMethods, withProps } from '@ngrx/signals';

import { AiCreditDataService } from '../../core/data/ai-credit-data.service';
import { isApiRequestError, type ApiError, type ApiErrorKind } from '../../core/http/api-error';
import { createRetryAfterWait } from '../../core/http/retry';
import { SessionStore } from '../../core/session/session.store';
import { TenantStore } from '../../core/session/tenant.store';

/** Refusals after which the values already on screen must not stay. */
const DROPS_VALUES: Partial<Record<ApiErrorKind, true>> = {
  unauthenticated: true,
  forbidden: true,
  not_found: true,
};

interface Outcome {
  readonly orgId: string;
  readonly view: AiCreditView | null;
  readonly failure: ApiError | null;
  readonly failed: boolean;
}

export const UsageCreditsStore = signalStore(
  withProps(() => {
    const data = inject(AiCreditDataService);
    const session = inject(SessionStore);
    const tenant = inject(TenantStore);
    const wait = createRetryAfterWait();
    inject(DestroyRef).onDestroy(wait.clear);

    const permitted = computed(() => session.has('usage:read'));
    // No grant or no tenant means no request at all.
    const scope = computed(() => (permitted() ? tenant.orgId() : null));
    const read = resource({
      params: () => scope() ?? undefined,
      loader: async ({ params: orgId, abortSignal }): Promise<Outcome> => {
        wait.clear();
        try {
          const view = await data.read(orgId, abortSignal);
          return { orgId, view, failure: null, failed: false };
        } catch (error) {
          const failure = isApiRequestError(error) ? error.error : null;
          if (!abortSignal.aborted) wait.start(failure?.retryAfterSeconds ?? null);
          return { orgId, view: null, failure, failed: true };
        }
      },
    });

    const served = linkedSignal<
      { orgId: string | null; outcome: Outcome | undefined },
      Outcome | null
    >({
      source: () => ({ orgId: scope(), outcome: read.value() }),
      computation: ({ orgId, outcome }, previous) => {
        const kept = previous?.value?.orgId === orgId ? previous.value : null;
        if (outcome?.orgId !== orgId) return kept;
        if (!outcome.failed) return outcome;
        const drop = outcome.failure !== null && DROPS_VALUES[outcome.failure.kind] === true;
        return { ...outcome, view: drop ? null : (kept?.view ?? null) };
      },
    });

    return {
      permitted,
      view: computed(() => served()?.view ?? null),
      failure: computed(() => served()?.failure ?? null),
      failed: computed(() => served()?.failed ?? false),
      loading: computed(() => read.isLoading()),
      retryReady: wait.ready,
      _reload: (): void => {
        read.reload();
      },
    };
  }),
  withComputed((store) => ({
    phase: computed(() => {
      if (store.view() !== null) return 'ready' as const;
      return store.failed() && !store.loading() ? ('error' as const) : ('loading' as const);
    }),
  })),
  withMethods((store) => ({
    refresh(): void {
      if (!store.loading() && store.retryReady()) store._reload();
    },
  })),
);
