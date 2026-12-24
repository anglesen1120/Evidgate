// Allow or withdraw issue creation on the tracker page. Allow starts a write consent and follows
// the allowlisted URL; withdraw asks first, then sends one DELETE under one key per opened dialog
// and refreshes the connection list (the server leaves the connection needing authorising again).
import { DOCUMENT } from '@angular/common';
import { computed, effect, inject, untracked } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { isApiRequestError, type ApiError } from '../../core/http/api-error';
import { createIntent, type Intent } from '../../core/http/intent';
import { createRetryAfterWait } from '../../core/http/retry';
import { SessionStore } from '../../core/session/session.store';
import {
  TrackerDataService,
  trackerRefusalOf,
  type TrackerProviderId,
  type TrackerRefusal,
} from '../../core/data/tracker-data.service';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { TrackerConnectionsStore, TRACKER_NAVIGATE } from './tracker-connections.store';

const PROJECT_WRITE = 'project:write';
const PROVIDERS: readonly TrackerProviderId[] = ['jira_cloud', 'linear'];

interface Throttled {
  readonly kind: 'throttled';
  readonly retryAfterSeconds: number | null;
}

/** `unknown`: a code this page has no words for; the request id is what support can look up. */
type Refused =
  | { readonly kind: 'forbidden' | 'failed' }
  | { readonly kind: 'unknown'; readonly requestId: string };

export type TrackerWriteFailure =
  { readonly kind: 'reauth_required' | 'provider_unavailable' } | Refused | Throttled;

export type TrackerWithdrawFailure = Refused | Throttled;

export interface TrackerWriteAction {
  readonly projectId: string;
  readonly busy: boolean;
  readonly failure: TrackerWriteFailure | null;
}

export interface TrackerWriteStateView {
  readonly busy: boolean;
  readonly failure: TrackerWriteFailure | null;
  readonly retryReady: boolean;
  /** A withdraw found the connection changed; the card says so until the next press on it. */
  readonly changed: boolean;
}

export type WriteAnnouncement =
  /** `changed`: the server no longer had the connection the dialog asked about. */
  | { readonly provider: TrackerProviderId; readonly kind: 'withdrawn' | 'changed' }
  | {
      readonly provider: TrackerProviderId;
      readonly kind: 'allow_failed';
      readonly failure: TrackerWriteFailure;
    };

interface WithdrawTarget {
  readonly projectId: string;
  readonly provider: TrackerProviderId;
  readonly connectionId: string;
}

interface WriteState {
  readonly actions: Readonly<Partial<Record<TrackerProviderId, TrackerWriteAction>>>;
  /** The project in which each provider's connection was found changed. */
  readonly changedIn: Readonly<Partial<Record<TrackerProviderId, string>>>;
  readonly target: WithdrawTarget | null;
  readonly withdrawing: boolean;
  readonly withdrawFailure: TrackerWithdrawFailure | null;
  readonly spoken: { readonly projectId: string; readonly value: WriteAnnouncement } | null;
}

const EMPTY: WriteState = {
  actions: {},
  changedIn: {},
  target: null,
  withdrawing: false,
  withdrawFailure: null,
  spoken: null,
};

/** A lost answer or a server fault asks for another try; only a code without words shows its id. */
function refusedAs(refusal: TrackerRefusal, error: ApiError): Refused {
  if (refusal.kind === 'forbidden') return { kind: 'forbidden' };
  const lost =
    refusal.kind === 'network' ||
    refusal.kind === 'unavailable' ||
    refusal.kind === 'session_expired' ||
    error.status >= 500;
  if (lost || error.requestId === null) return { kind: 'failed' };
  return { kind: 'unknown', requestId: error.requestId };
}

export const TrackerWriteStore = signalStore(
  withState(EMPTY),
  withProps(() => ({
    _data: inject(TrackerDataService),
    _connections: inject(TrackerConnectionsStore),
    _session: inject(SessionStore),
    _policy: inject(NarrowMutationPolicy),
    _navigate: inject(TRACKER_NAVIGATE),
    _document: inject(DOCUMENT),
    _allowWaits: { jira_cloud: createRetryAfterWait(), linear: createRetryAfterWait() },
    _withdrawWait: createRetryAfterWait(),
    _allow: { jira_cloud: null as AbortController | null, linear: null as AbortController | null },
    _withdraw: { intent: null as Intent | null, attempt: 0 },
  })),
  withComputed((store) => {
    const projectId = computed(() => store._session.currentProject()?.id ?? null);
    const canWrite = computed(() => store._session.has(PROJECT_WRITE));
    return {
      projectId,
      canWrite,
      /** Per-provider busy, failure and whether a throttled retry may start now. */
      states: computed((): Readonly<Record<TrackerProviderId, TrackerWriteStateView>> => {
        const actions = store.actions();
        const changedIn = store.changedIn();
        const build = (provider: TrackerProviderId): TrackerWriteStateView => {
          const action = actions[provider];
          const current = action?.projectId === projectId() ? action : null;
          return {
            busy: current?.busy ?? false,
            failure: current?.failure ?? null,
            retryReady: store._allowWaits[provider].ready(),
            changed: changedIn[provider] !== undefined && changedIn[provider] === projectId(),
          };
        };
        return { jira_cloud: build('jira_cloud'), linear: build('linear') };
      }),
      announcement: computed(() => {
        const spoken = store.spoken();
        return spoken && spoken.projectId === projectId() ? spoken.value : null;
      }),
      withdrawTarget: computed(() => {
        const target = store.target();
        return target && target.projectId === projectId() ? target : null;
      }),
      withdrawRetryReady: store._withdrawWait.ready,
    };
  }),
  withMethods((store) => {
    const set = (provider: TrackerProviderId, action: TrackerWriteAction | null): void => {
      patchState(store, (state) => {
        const actions = { ...state.actions };
        if (action) actions[provider] = action;
        else delete actions[provider];
        return { actions };
      });
    };
    /** Another press is possible again after Back restores the page from its cache. */
    const resetBusy = (): void => {
      for (const provider of PROVIDERS) if (store.actions()[provider]?.busy) set(provider, null);
    };
    const setChanged = (provider: TrackerProviderId, projectId: string | null): void => {
      patchState(store, (state) => {
        const changedIn = { ...state.changedIn };
        if (projectId === null) delete changedIn[provider];
        else changedIn[provider] = projectId;
        return { changedIn };
      });
    };
    return { _set: set, _setChanged: setChanged, _resetBusy: resetBusy };
  }),
  withMethods((store) => ({
    /** A press on the card supersedes the sentence about its earlier withdraw. */
    clearChanged(provider: TrackerProviderId): void {
      store._setChanged(provider, null);
    },
    /** Starts the write consent for the provider's active connection and follows its URL. */
    async allow(provider: TrackerProviderId): Promise<void> {
      const projectId = store.projectId();
      const wait = store._allowWaits[provider];
      const busy = store.states()[provider].busy;
      if (!projectId || busy || !wait.ready()) return;
      if (!store.canWrite() || !store._policy.allowsMutation()) return;
      const card = store._connections.cards().find((item) => item.provider === provider);
      const connection = card?.connection ?? null;
      if (!connection || connection.state !== 'active') return;
      const fail = (failure: TrackerWriteFailure): void => {
        store._set(provider, { projectId, busy: false, failure });
        // A throttled answer speaks through its own panel.
        if (failure.kind !== 'throttled')
          patchState(store, {
            spoken: { projectId, value: { provider, kind: 'allow_failed', failure } },
          });
      };
      const controller = new AbortController();
      const { signal } = controller;
      store._allow[provider] = controller;
      store._set(provider, { projectId, busy: true, failure: null });
      store._setChanged(provider, null);
      patchState(store, { spoken: null });
      try {
        const { authorizationUrl } = await store._data.authorizeWrite(
          projectId,
          connection.id,
          provider,
          signal,
        );
        if (signal.aborted) return;
        if (store.projectId() !== projectId) {
          store._set(provider, null);
          return;
        }
        // Stays busy while the browser leaves, so a second press starts no second consent.
        if (authorizationUrl === null) fail({ kind: 'failed' });
        else store._navigate(authorizationUrl);
      } catch (cause: unknown) {
        if (signal.aborted) return;
        const refusal = trackerRefusalOf(cause);
        if (!refusal || !isApiRequestError(cause) || store.projectId() !== projectId) {
          store._set(provider, null);
          if (!refusal) throw cause;
          return;
        }
        if (refusal.kind === 'throttled') {
          wait.start(refusal.retryAfterSeconds);
          fail({ kind: 'throttled', retryAfterSeconds: refusal.retryAfterSeconds });
        } else if (refusal.kind === 'reauth_required' || refusal.kind === 'provider_unavailable') {
          fail({ kind: refusal.kind });
        } else fail(refusedAs(refusal, cause.error));
        if (refusal.kind === 'reauth_required' || refusal.kind === 'not_found')
          store._connections.refresh();
      } finally {
        if (store._allow[provider] === controller) store._allow[provider] = null;
      }
    },
  })),
  withMethods((store) => ({
    /** Explicit retry of a throttled allow once its Retry-After wait is over. */
    async retry(provider: TrackerProviderId): Promise<void> {
      const state = store.states()[provider];
      if (!state.retryReady || state.busy) return;
      if (state.failure?.kind !== 'throttled') return;
      await store.allow(provider);
    },
    /** Opens the withdraw confirmation with one idempotency key for this dialog. */
    openWithdraw(provider: TrackerProviderId): void {
      const projectId = store.projectId();
      const connection = store._connections
        .cards()
        .find((item) => item.provider === provider)?.connection;
      if (!projectId || !connection || connection.state !== 'active') return;
      if (!connection.capabilities.create_issue) return;
      if (!store.canWrite() || !store._policy.allowsMutation()) return;
      store._withdraw.intent = createIntent();
      store._setChanged(provider, null);
      patchState(store, {
        target: { projectId, provider, connectionId: connection.id },
        withdrawFailure: null,
        withdrawing: false,
        spoken: null,
      });
    },
    closeWithdraw(): void {
      store._withdraw.intent = null;
      store._withdrawWait.clear();
      patchState(store, { target: null, withdrawFailure: null, withdrawing: false });
    },
    /**
     * Sends the withdraw under the dialog's key. True when the dialog has nothing left to do; the
     * target stays until the dialog has closed and returned focus.
     */
    async confirmWithdraw(): Promise<boolean> {
      const target = store.withdrawTarget();
      const intent = store._withdraw.intent;
      if (!target || !intent || store.withdrawing() || !store._withdrawWait.ready()) return false;
      if (!store.canWrite() || !store._policy.allowsMutation()) return false;
      const { projectId, provider, connectionId } = target;
      const attempt = ++store._withdraw.attempt;
      patchState(store, { withdrawing: true, withdrawFailure: null });
      try {
        await store._data.withdrawWrite(projectId, connectionId, intent.idempotencyKey);
      } catch (cause: unknown) {
        if (attempt !== store._withdraw.attempt) return false;
        const refusal = trackerRefusalOf(cause);
        if (!refusal || !isApiRequestError(cause)) throw cause;
        if (store.projectId() !== projectId) return false;
        if (cause.error.kind === 'not_found' || cause.error.kind === 'conflict') {
          store._withdraw.intent = null;
          store._connections.refresh();
          store._setChanged(provider, projectId);
          patchState(store, {
            spoken: { projectId, value: { provider, kind: 'changed' } },
          });
          return true;
        }
        if (refusal.kind === 'throttled') {
          store._withdrawWait.start(refusal.retryAfterSeconds);
          patchState(store, {
            withdrawFailure: { kind: 'throttled', retryAfterSeconds: refusal.retryAfterSeconds },
          });
        } else patchState(store, { withdrawFailure: refusedAs(refusal, cause.error) });
        return false;
      } finally {
        if (attempt === store._withdraw.attempt) patchState(store, { withdrawing: false });
      }
      if (attempt !== store._withdraw.attempt || store.projectId() !== projectId) return false;
      store._withdraw.intent = null;
      store._connections.refresh();
      patchState(store, {
        spoken: { projectId, value: { provider, kind: 'withdrawn' } },
      });
      return true;
    },
    /** Another project: nothing of the last one may come back. */
    resetForProject(): void {
      for (const provider of PROVIDERS) {
        store._allow[provider]?.abort();
        store._allow[provider] = null;
        store._allowWaits[provider].clear();
      }
      store._withdraw.intent = null;
      store._withdraw.attempt += 1;
      store._withdrawWait.clear();
      patchState(store, { ...EMPTY });
    },
  })),
  withHooks((store) => {
    const onPageShow = (event: PageTransitionEvent): void => {
      if (event.persisted) store._resetBusy();
    };
    const view = store._document.defaultView;
    return {
      onInit: () => {
        view?.addEventListener('pageshow', onPageShow);
        let seen: string | null | undefined;
        effect(() => {
          const id = store.projectId();
          const switched = seen !== undefined && seen !== id;
          seen = id;
          if (switched) untracked(() => store.resetForProject());
        });
      },
      onDestroy: () => {
        view?.removeEventListener('pageshow', onPageShow);
        for (const provider of PROVIDERS) {
          store._allow[provider]?.abort();
          store._allowWaits[provider].clear();
        }
        store._withdrawWait.clear();
      },
    };
  }),
);
