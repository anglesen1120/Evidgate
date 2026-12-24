// Whether this viewer can file a failed result, and which tracker connections may file. Provided
// by the hosting page or component, so one read serves every failed result on that screen. Only
// an active connection that holds write consent ("create issue" capability) may file.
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
import { createRetryAfterWait } from '../../core/http/retry';
import { SessionStore } from '../../core/session/session.store';
import {
  TrackerDataService,
  type TrackerConnectionDto,
} from '../../core/data/tracker-data.service';
import type { FilingConnection } from './filing-model';

export const TRACKER_CREATE_ISSUE = 'tracker:create_issue';
const PROJECT_READ = 'project:read';

interface AvailabilityState {
  readonly epoch: number;
  readonly status: 'loading' | 'ready' | 'error';
  readonly connections: readonly FilingConnection[];
  /** The refusal that ended the last read; the entry words it and can offer its wait. */
  readonly failure: ApiError | null;
}

const EMPTY: AvailabilityState = {
  epoch: 0,
  status: 'loading',
  connections: [],
  failure: null,
};

/** The connections that may file, in list order: active and holding the create-issue capability. */
export function filingConnections(
  items: readonly TrackerConnectionDto[],
): readonly FilingConnection[] {
  return items
    .filter((item) => item.state === 'active' && item.capabilities.create_issue)
    .map((item) => ({ id: item.id, provider: item.provider }));
}

export const FilingAvailabilityStore = signalStore(
  withState(EMPTY),
  withProps(() => ({
    _data: inject(TrackerDataService),
    _session: inject(SessionStore),
    _wait: createRetryAfterWait(),
    // Holders: a prop copied into a later block keeps the object, not a reassigned primitive.
    _run: { abort: null as AbortController | null, attempt: 0 },
    _end: { stop: null as (() => void) | null },
  })),
  withComputed((store) => ({
    /** `tracker:create_issue` is the right to file; without it the action is absent from the DOM. */
    permitted: computed(() => store._session.has(TRACKER_CREATE_ISSUE)),
    projectId: computed(() => store._session.currentProject()?.id ?? null),
    /** Whether the tracker page can be opened without a dead link (the viewer may read the project). */
    canOpenTrackers: computed(
      () => store._session.has(PROJECT_READ) && store._session.currentProject() !== null,
    ),
  })),
  withMethods((store) => {
    const load = async (projectId: string): Promise<void> => {
      const attempt = ++store._run.attempt;
      store._run.abort?.abort();
      const controller = new AbortController();
      store._run.abort = controller;
      patchState(store, { status: 'loading', connections: [], failure: null });
      try {
        const { items } = await store._data.listConnections(projectId, controller.signal);
        if (attempt !== store._run.attempt || controller.signal.aborted) return;
        patchState(store, {
          status: 'ready',
          connections: filingConnections(items),
          failure: null,
        });
      } catch (cause: unknown) {
        if (attempt !== store._run.attempt || controller.signal.aborted) return;
        const error = isApiRequestError(cause) ? cause.error : null;
        if (error) store._wait.start(error.retryAfterSeconds);
        patchState(store, { status: 'error', connections: [], failure: error });
      } finally {
        if (store._run.abort === controller) store._run.abort = null;
      }
    };
    const resetForProject = (): void => {
      store._run.abort?.abort();
      store._run.abort = null;
      store._run.attempt += 1;
      store._wait.clear();
      patchState(store, { status: 'loading', connections: [], failure: null });
      const projectId = store.projectId();
      if (projectId && store.permitted()) void load(projectId);
    };
    return { _load: load, _resetForProject: resetForProject };
  }),
  withHooks((store) => ({
    onInit: () => {
      let seen: string | null | undefined;
      effect(() => {
        const id = store.projectId();
        const switched = seen !== undefined && seen !== id;
        seen = id;
        if (switched) untracked(() => store._resetForProject());
      });
      store._end.stop = store._session.onSessionEnd(() => {
        store._run.abort?.abort();
        store._run.abort = null;
        store._run.attempt += 1;
        store._wait.clear();
        patchState(store, { status: 'loading', connections: [], failure: null });
      });
    },
    onDestroy: () => {
      store._run.abort?.abort();
      store._run.abort = null;
      store._run.attempt += 1;
      store._wait.clear();
      store._end.stop?.();
      store._end.stop = null;
    },
  })),
  withMethods((store) => ({
    /** Re-reads the list for the current project and permission (a 429 wait gates it). */
    retry(): void {
      const projectId = store.projectId();
      if (!projectId || !store.permitted() || !store._wait.ready()) return;
      void store._load(projectId);
    },
    /** Loads for the page that hosts the store; the host calls it once on open. */
    reload(): void {
      const projectId = store.projectId();
      if (!projectId || !store.permitted()) {
        patchState(store, { status: 'ready', connections: [], failure: null });
        return;
      }
      void store._load(projectId);
    },
    retryReady(): boolean {
      return store._wait.ready();
    },
  })),
);
