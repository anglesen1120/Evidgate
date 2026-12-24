import { DOCUMENT } from '@angular/common';
import {
  computed,
  effect,
  inject,
  InjectionToken,
  linkedSignal,
  resource,
  untracked,
} from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
  type WritableStateSource,
} from '@ngrx/signals';
import {
  TrackerDataService,
  trackerRefusalOf,
  type TrackerConnectionDto,
  type TrackerProviderId,
  type TrackerRefusal,
} from '../../core/data/tracker-data.service';
import { isApiRequestError } from '../../core/http/api-error';
import { createIntent, type Intent } from '../../core/http/intent';
import { createRetryAfterWait } from '../../core/http/retry';
import {
  connectionStateOf,
  consentNoticeStale,
  consentVariant,
  type ConsentOutcome,
  type ConsentVariant,
} from './tracker-consent-return';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import {
  TRACKER_CONSENT_COPY,
  TRACKER_DISCONNECT_COPY,
  TRACKER_PAGE_COPY,
  TRACKER_PROVIDERS,
} from './tracker-page.copy';
import { TRACKER_PROVIDER_NAMES } from './tracker-work.copy';

const PROJECT_READ = 'project:read';
const PROJECT_WRITE = 'project:write';

/** The full-page hand-over to the consent screen; a token so a spec records instead of leaving. */
export const TRACKER_NAVIGATE = new InjectionToken<(url: string) => void>(
  'evidgate.integrations.navigate',
  {
    providedIn: 'root',
    factory: () => {
      const document = inject(DOCUMENT);
      return (url: string): void => document.defaultView?.location.assign(url);
    },
  },
);

const CONSENT_OUTCOMES: readonly ConsentOutcome[] = ['connected', 'cancelled', 'failed'];

export interface TrackerConsentNotice {
  readonly projectId: string;
  readonly provider: TrackerProviderId;
  /**
   * `unconfirmed`: the redirect said connected but the server's list does not.
   * `write_enabled`: the return turned issue creation on (an active connection now holds it).
   * `write_unchanged`: a cancelled or failed write consent; reading still works.
   */
  readonly variant: ConsentVariant;
}

export type TrackerCardFailure =
  | { readonly kind: 'provider_unavailable' | 'connection_exists' | 'forbidden' | 'failed' }
  | { readonly kind: 'throttled'; readonly retryAfterSeconds: number | null };

export type TrackerDisconnectFailure =
  | { readonly kind: 'failed' }
  | { readonly kind: 'throttled'; readonly retryAfterSeconds: number | null };

interface CardAction {
  readonly projectId: string;
  readonly busy: boolean;
  readonly failure: TrackerCardFailure | null;
}

export interface TrackerCard {
  readonly provider: TrackerProviderId;
  readonly connection: TrackerConnectionDto | null;
  readonly busy: boolean;
  readonly failure: TrackerCardFailure | null;
  readonly retryReady: boolean;
}

interface DisconnectTarget {
  readonly projectId: string;
  readonly provider: TrackerProviderId;
  readonly connectionId: string;
}

interface Listing {
  readonly projectId: string;
  readonly items: readonly TrackerConnectionDto[];
}

interface State {
  readonly tick: number;
  readonly pendingConsent: {
    readonly projectId: string;
    readonly provider: TrackerProviderId;
    readonly outcome: ConsentOutcome;
  } | null;
  readonly arrival: TrackerConsentNotice | null;
  readonly spoken: { readonly projectId: string; readonly text: string } | null;
  readonly actions: Readonly<Partial<Record<TrackerProviderId, CardAction>>>;
  readonly target: DisconnectTarget | null;
  readonly disconnecting: boolean;
  readonly disconnectFailure: TrackerDisconnectFailure | null;
}

const EMPTY: State = {
  tick: 0,
  pendingConsent: null,
  arrival: null,
  spoken: null,
  actions: {},
  target: null,
  disconnecting: false,
  disconnectFailure: null,
};

/** The live connection when there is one, else the newest disconnected one, else none. */
function shownConnection(
  items: readonly TrackerConnectionDto[],
  provider: TrackerProviderId,
): TrackerConnectionDto | null {
  let shown: TrackerConnectionDto | null = null;
  for (const item of items) {
    if (item.provider !== provider) continue;
    if (item.state !== 'disconnected') return item;
    if (shown === null || item.created_at > shown.created_at) shown = item;
  }
  return shown;
}

/** Applies a consent return to the first list read of its project; the list decides the outcome. */
function settleConsent(
  store: WritableStateSource<State>,
  state: Pick<State, 'pendingConsent' | 'arrival'>,
  projectId: string,
  items: readonly TrackerConnectionDto[],
): void {
  const pending = state.pendingConsent;
  if (pending?.projectId !== projectId) {
    if (state.arrival && state.arrival.projectId !== projectId)
      patchState(store, { arrival: null });
    return;
  }
  const { provider, outcome } = pending;
  const variant = consentVariant(outcome, connectionStateOf(items, provider));
  const text = TRACKER_CONSENT_COPY[variant].title(TRACKER_PROVIDER_NAMES[provider]);
  patchState(store, {
    pendingConsent: null,
    arrival: { projectId, provider, variant },
    spoken: { projectId, text },
  });
}

/** What a refused connect shows on its card and says aloud (null: the card's own panel speaks). */
function connectOutcome(
  refusal: TrackerRefusal,
  provider: TrackerProviderId,
): { readonly failure: TrackerCardFailure; readonly text: string | null } {
  const name = TRACKER_PROVIDER_NAMES[provider];
  switch (refusal.kind) {
    case 'provider_unavailable':
      return { failure: { kind: 'provider_unavailable' }, text: TRACKER_PAGE_COPY.notSetUp(name) };
    case 'connection_exists':
      return {
        failure: { kind: 'connection_exists' },
        text: TRACKER_PAGE_COPY.alreadyConnected(name),
      };
    case 'throttled':
      return {
        failure: { kind: 'throttled', retryAfterSeconds: refusal.retryAfterSeconds },
        text: null,
      };
    case 'forbidden':
      return { failure: { kind: 'forbidden' }, text: TRACKER_PAGE_COPY.forbidden(provider) };
    default:
      return { failure: { kind: 'failed' }, text: TRACKER_PAGE_COPY.openFailed(name) };
  }
}

function setAction(
  store: WritableStateSource<State>,
  provider: TrackerProviderId,
  action: CardAction | null,
): void {
  patchState(store, (state) => {
    const actions = { ...state.actions };
    if (action) actions[provider] = action;
    else delete actions[provider];
    return { actions };
  });
}

export const TrackerConnectionsStore = signalStore(
  withState(EMPTY),
  withProps(() => ({
    _data: inject(TrackerDataService),
    _session: inject(SessionStore),
    _policy: inject(NarrowMutationPolicy),
    _navigate: inject(TRACKER_NAVIGATE),
    _document: inject(DOCUMENT),
    _readWait: createRetryAfterWait(),
    _connectWaits: { jira_cloud: createRetryAfterWait(), linear: createRetryAfterWait() },
    _disconnectWait: createRetryAfterWait(),
    _disconnect: { intent: null as Intent | null, attempt: 0 },
    // One aborter per provider: a second Connect must not drop the first request's abort.
    _connect: {
      jira_cloud: null as AbortController | null,
      linear: null as AbortController | null,
    },
  })),
  withComputed((store) => ({
    canRead: computed(() => store._session.has(PROJECT_READ)),
    canWrite: computed(() => store._session.has(PROJECT_WRITE)),
    /** Import lives on the cards, which are writer and desktop only. */
    canImport: computed(() => store._session.has(PROJECT_WRITE) && store._policy.canMutate()),
    projectId: computed(() => store._session.currentProject()?.id ?? null),
  })),
  withProps((store) => ({
    _list: resource({
      params: () => {
        const projectId = store.canRead() ? store.projectId() : null;
        return projectId ? { projectId, tick: store.tick() } : undefined;
      },
      loader: async ({ params, abortSignal }): Promise<Listing> => {
        try {
          const { items } = await store._data.listConnections(params.projectId, abortSignal);
          if (!abortSignal.aborted)
            settleConsent(
              store,
              { pendingConsent: store.pendingConsent(), arrival: store.arrival() },
              params.projectId,
              items,
            );
          return { projectId: params.projectId, items };
        } catch (cause) {
          if (!abortSignal.aborted && isApiRequestError(cause))
            store._readWait.start(cause.error.retryAfterSeconds);
          throw cause;
        }
      },
    }),
  })),
  withProps((store) => ({
    // A refresh of the same project keeps the last list on screen, so card state is not lost.
    _loaded: linkedSignal<Listing | null, Listing | null>({
      source: () => (store._list.hasValue() ? store._list.value() : null),
      computation: (value, previous) => value ?? previous?.value ?? null,
    }),
  })),
  withComputed((store) => {
    const items = computed(() => {
      const loaded = store._loaded();
      return loaded && loaded.projectId === store.projectId() ? loaded.items : null;
    });
    const cards = computed((): readonly TrackerCard[] =>
      TRACKER_PROVIDERS.map((provider) => {
        const action = store.actions()[provider];
        const current = action?.projectId === store.projectId() ? action : null;
        return {
          provider,
          connection: shownConnection(items() ?? [], provider),
          busy: current?.busy ?? false,
          failure: current?.failure ?? null,
          retryReady: store._connectWaits[provider].ready(),
        };
      }),
    );
    return {
      cards,
      status: computed<'loading' | 'ready' | 'error'>(() => {
        if (store._list.error()) return 'error';
        return items() ? 'ready' : 'loading';
      }),
      error: computed(() => {
        const failure = store._list.error();
        return isApiRequestError(failure) ? failure.error : null;
      }),
      retryEligible: store._readWait.ready,
      disconnectRetryReady: store._disconnectWait.ready,
      notice: computed(() => {
        const arrival = store.arrival();
        if (!arrival || arrival.projectId !== store.projectId()) return null;
        // A success notice must not outlive what the connection announced.
        const card = cards().find((item) => item.provider === arrival.provider);
        const connection = card?.connection ?? null;
        const stale = consentNoticeStale(arrival.variant, {
          active: connection?.state === 'active',
          createIssue: connection?.capabilities.create_issue === true,
        });
        return stale ? null : arrival;
      }),
      announcement: computed(() => {
        const spoken = store.spoken();
        return spoken && spoken.projectId === store.projectId() ? spoken.text : '';
      }),
      disconnectTarget: computed(() => {
        const target = store.target();
        return target && target.projectId === store.projectId() ? target : null;
      }),
    };
  }),
  withMethods((store) => ({
    /** Reads the two consent return parameters once; anything else is ignored. */
    receiveConsent(tracker: string | null, consent: string | null): void {
      const provider = TRACKER_PROVIDERS.find((value) => value === tracker);
      const outcome = CONSENT_OUTCOMES.find((value) => value === consent);
      const projectId = store.projectId();
      if (provider && outcome && projectId)
        patchState(store, { pendingConsent: { projectId, provider, outcome } });
    },
    refresh(): void {
      patchState(store, { tick: store.tick() + 1 });
    },
    resetBusy(): void {
      for (const provider of TRACKER_PROVIDERS)
        if (store.actions()[provider]?.busy) setAction(store, provider, null);
    },
    /** Another project: nothing of the last one may come back when the user returns to it. */
    resetForProject(): void {
      for (const provider of TRACKER_PROVIDERS) {
        store._connect[provider]?.abort();
        store._connect[provider] = null;
      }
      store._disconnect.intent = null;
      store._disconnect.attempt += 1;
      for (const wait of [...Object.values(store._connectWaits), store._disconnectWait])
        wait.clear();
      patchState(store, {
        pendingConsent: null,
        arrival: null,
        spoken: null,
        actions: {},
        target: null,
        disconnecting: false,
        disconnectFailure: null,
      });
    },
  })),
  withMethods((store) => ({
    retry(): void {
      if (store._readWait.ready()) store.refresh();
    },
    async connect(provider: TrackerProviderId): Promise<void> {
      const projectId = store.projectId();
      const wait = store._connectWaits[provider];
      const busy = store.cards().some((card) => card.provider === provider && card.busy);
      if (!projectId || busy || !wait.ready()) return;
      if (!store.canWrite() || !store._policy.allowsMutation()) return;
      const fail = (failure: TrackerCardFailure, text: string | null): void => {
        setAction(store, provider, { projectId, busy: false, failure });
        if (text) patchState(store, { spoken: { projectId, text } });
      };
      // Leaving the page or the project aborts the request: a late answer must not navigate.
      const controller = new AbortController();
      const { signal } = controller;
      store._connect[provider] = controller;
      setAction(store, provider, { projectId, busy: true, failure: null });
      patchState(store, { arrival: null, spoken: null });
      try {
        const { authorizationUrl } = await store._data.authorize(projectId, provider, signal);
        if (signal.aborted) return;
        if (store.projectId() !== projectId) setAction(store, provider, null);
        else if (authorizationUrl === null)
          fail({ kind: 'failed' }, TRACKER_PAGE_COPY.openFailed(TRACKER_PROVIDER_NAMES[provider]));
        else store._navigate(authorizationUrl);
      } catch (cause) {
        if (signal.aborted) return;
        const refusal = trackerRefusalOf(cause);
        if (!refusal || store.projectId() !== projectId) {
          setAction(store, provider, null);
          if (!refusal) throw cause;
          return;
        }
        const outcome = connectOutcome(refusal, provider);
        if (refusal.kind === 'throttled') wait.start(refusal.retryAfterSeconds);
        fail(outcome.failure, outcome.text);
        if (refusal.kind === 'connection_exists') store.refresh();
      } finally {
        if (store._connect[provider] === controller) store._connect[provider] = null;
      }
    },
  })),
  withMethods((store) => ({
    openDisconnect(provider: TrackerProviderId): void {
      const projectId = store.projectId();
      const connection = store.cards().find((card) => card.provider === provider)?.connection;
      if (!projectId || !connection || connection.state === 'disconnected') return;
      if (!store.canWrite() || !store._policy.allowsMutation()) return;
      store._disconnect.intent = createIntent();
      patchState(store, {
        target: { projectId, provider, connectionId: connection.id },
        disconnectFailure: null,
        disconnecting: false,
        spoken: null,
      });
    },
    closeDisconnect(): void {
      store._disconnect.intent = null;
      store._disconnectWait.clear();
      patchState(store, { target: null, disconnectFailure: null, disconnecting: false });
    },
    /** True when the dialog has nothing left to do: disconnected, or the connection is gone. */
    async confirmDisconnect(): Promise<boolean> {
      const target = store.disconnectTarget();
      const intent = store._disconnect.intent;
      if (!target || !intent || store.disconnecting() || !store._disconnectWait.ready())
        return false;
      if (!store.canWrite() || !store._policy.allowsMutation()) return false;
      const { projectId, provider, connectionId } = target;
      const attempt = ++store._disconnect.attempt;
      patchState(store, { disconnecting: true, disconnectFailure: null });
      try {
        await store._data.disconnect(projectId, connectionId, intent.idempotencyKey);
      } catch (cause) {
        // A project switch or a newer attempt owns the dialog now; this answer writes nothing.
        if (attempt !== store._disconnect.attempt) return false;
        const refusal = trackerRefusalOf(cause);
        if (!refusal || !isApiRequestError(cause)) throw cause;
        if (store.projectId() !== projectId) return false;
        if (cause.error.kind === 'not_found' || cause.error.kind === 'conflict') {
          store.refresh();
          return true;
        }
        if (refusal.kind === 'throttled') {
          store._disconnectWait.start(refusal.retryAfterSeconds);
          patchState(store, {
            disconnectFailure: {
              kind: 'throttled',
              retryAfterSeconds: refusal.retryAfterSeconds,
            },
          });
        } else patchState(store, { disconnectFailure: { kind: 'failed' } });
        return false;
      } finally {
        if (attempt === store._disconnect.attempt) patchState(store, { disconnecting: false });
      }
      if (attempt !== store._disconnect.attempt || store.projectId() !== projectId) return false;
      const text = TRACKER_DISCONNECT_COPY.done(TRACKER_PROVIDER_NAMES[provider]);
      patchState(store, { spoken: { projectId, text } });
      store.refresh();
      return true;
    },
  })),
  withHooks((store) => {
    // Browser Back restores the page with its busy button still set.
    const onPageShow = (event: PageTransitionEvent): void => {
      if (event.persisted) store.resetBusy();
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
        store._connect.jira_cloud?.abort();
        store._connect.linear?.abort();
        store._readWait.clear();
        store._connectWaits.jira_cloud.clear();
        store._connectWaits.linear.clear();
        store._disconnectWait.clear();
      },
    };
  }),
);
