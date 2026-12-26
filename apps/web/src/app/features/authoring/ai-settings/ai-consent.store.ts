import { computed, effect, inject, resource, untracked } from '@angular/core';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';

import { HealingOptInDataService } from '../../../core/data/healing-optin-data.service';
import { IdentityDataService } from '../../../core/data/identity-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { createIntent, type Intent } from '../../../core/http/intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import {
  CONSENT_CONFIGURE,
  CONSENT_READ,
  type ConsentFailure,
  type ConsentReading,
  type ConsentView,
} from './ai-consent.model';

async function readConsent(
  data: HealingOptInDataService,
  org: string,
  signal?: AbortSignal,
): Promise<ConsentReading> {
  let cursor: string | undefined;
  for (;;) {
    const page = await data.list(org, cursor, signal);
    const latest = page.items.find((row) => row.provider === page.provider) ?? null;
    if (latest !== null || page.provider === null || page.next_cursor === null) {
      return {
        provider: page.provider,
        soleConsentAvailable: page.sole_consent_available,
        latest,
      };
    }
    cursor = page.next_cursor;
  }
}

export const AiConsentStore = signalStore(
  withState({ busy: false, failure: null as ConsentFailure | null }),
  withProps(() => ({
    data: inject(HealingOptInDataService),
    identity: inject(IdentityDataService),
    session: inject(SessionStore),
    viewport: inject(NarrowMutationPolicy),
    retryWait: createRetryAfterWait(),
    // A write whose answer never arrived is retried under the same key.
    intents: new Map<string, Intent>(),
  })),
  withProps((store) => {
    const canRead = computed(
      () => store.session.has(CONSENT_READ) || store.session.has(CONSENT_CONFIGURE),
    );
    const consent = resource({
      params: () => (canRead() ? store.session.currentOrg()?.id : undefined),
      loader: ({ params, abortSignal }) => readConsent(store.data, params, abortSignal),
    });
    // Only an existing consent names people, and only "you" is ever named.
    const me = resource({
      params: () =>
        consent.hasValue() && consent.value().latest?.state === 'active' ? true : undefined,
      loader: ({ abortSignal }) => store.identity.getMyProfile(abortSignal),
    });
    return { canRead, consent, me };
  }),
  withProps((store) => ({
    canConfigure: computed(() => store.session.has(CONSENT_CONFIGURE)),
    loadError: computed(() => {
      const error = store.consent.error();
      return isApiRequestError(error) ? error.error : null;
    }),
    myId: computed(() => (store.me.hasValue() ? store.me.value().id : null)),
  })),
  withProps((store) => ({
    view: computed((): ConsentView => {
      if (!store.canRead()) return { kind: 'restricted' };
      if (store.consent.error() !== undefined) return { kind: 'error' };
      if (!store.consent.hasValue()) return { kind: 'loading' };
      const { provider, soleConsentAvailable, latest } = store.consent.value();
      if (provider === null) return { kind: 'unconfigured' };
      if (latest?.state === 'active') return { kind: 'active', provider, row: latest };
      return {
        kind: soleConsentAvailable && store.canConfigure() ? 'offer' : 'manual',
        provider,
        pending: latest?.state === 'requested' ? latest : null,
        ended: latest === null || latest.state === 'requested' ? null : latest.state,
      };
    }),
  })),
  withMethods((store) => {
    const scope = (): string | undefined => store.session.currentOrg()?.id;

    async function send<T>(key: string, write: (intent: Intent) => Promise<T>): Promise<T> {
      const intent = store.intents.get(key) ?? createIntent();
      store.intents.set(key, intent);
      try {
        const answer = await write(intent);
        store.intents.delete(key);
        return answer;
      } catch (reason) {
        const unknown =
          isApiRequestError(reason) &&
          (reason.error.kind === 'network' || reason.error.kind === 'timeout');
        if (!unknown) store.intents.delete(key);
        throw reason;
      }
    }

    // Awaited, so the card never offers an action against the rows the write just replaced.
    async function refresh(org: string): Promise<void> {
      try {
        const reading = await readConsent(store.data, org);
        if (scope() === org) store.consent.set(reading);
      } catch {
        if (scope() === org) store.consent.reload();
      }
    }

    async function mutate(
      write: (org: string, saved: () => void) => Promise<void>,
    ): Promise<boolean> {
      const org = scope();
      if (
        org === undefined ||
        store.busy() ||
        !store.canConfigure() ||
        !store.retryWait.ready() ||
        !store.viewport.allowsMutation()
      ) {
        return false;
      }
      patchState(store, { busy: true, failure: null });
      let requestSaved = false;
      let done = false;
      try {
        await write(org, () => (requestSaved = true));
        done = true;
      } catch (reason) {
        if (!isApiRequestError(reason)) throw reason;
        if (scope() === org) {
          store.retryWait.start(reason.error.retryAfterSeconds);
          patchState(store, { failure: { error: reason.error, requestSaved } });
        }
      } finally {
        await refresh(org);
        if (scope() === org) patchState(store, { busy: false });
      }
      return done;
    }

    return {
      /** Sole-member consent: request, then approve. An open request is approved, not repeated. */
      turnOn(): Promise<boolean> {
        const view = store.view();
        if (view.kind !== 'offer') return Promise.resolve(false);
        return mutate(async (org, saved) => {
          let row = view.pending;
          // Only the requester may say "I am the only member"; another's request is approved plainly.
          let own = true;
          if (row === null) {
            row = await send(`request:${org}:${view.provider}`, (intent) =>
              store.data.request(org, { provider: view.provider, scope: { all: true } }, intent),
            );
            saved();
          } else {
            saved();
            const profile = await store.identity.getMyProfile(new AbortController().signal);
            own = profile.id === row.requested_by;
          }
          const id = row.id;
          await send(`approve:${id}:${own}`, (intent) =>
            store.data.approve(
              org,
              id,
              own
                ? { test_data_only_acknowledged: true, sole_member_acknowledged: true }
                : { test_data_only_acknowledged: true },
              intent,
            ),
          );
        });
      },
      withdraw(id: string, reason: string): Promise<boolean> {
        const view = store.view();
        if (view.kind !== 'active' || view.row.id !== id) return Promise.resolve(false);
        return mutate(async (org) => {
          await send(`revoke:${id}:${reason}`, (intent) =>
            store.data.revoke(org, id, { reason }, intent),
          );
        });
      },
      clearFailure(): void {
        patchState(store, { failure: null });
      },
    };
  }),
  withHooks({
    onInit(store) {
      let previous = store.session.currentOrg()?.id;
      effect(() => {
        const current = store.session.currentOrg()?.id;
        if (current === previous) return;
        previous = current;
        untracked(() => {
          store.retryWait.clear();
          store.intents.clear();
          patchState(store, { busy: false, failure: null });
        });
      });
    },
  }),
);
