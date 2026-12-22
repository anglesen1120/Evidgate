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
import {
  TrackerDataService,
  trackerRefusalOf,
  type TrackerImportPreviewResponse,
  type TrackerImportRequest,
  type TrackerImportResponse,
  type TrackerProviderId,
  type TrackerRefusal,
  type TrackerResourceResponse,
} from '../../core/data/tracker-data.service';
import { isApiRequestError } from '../../core/http/api-error';
import { createRetryAfterWait } from '../../core/http/retry';
import type { TrackerWorkLink } from './tracker-sync.store';
import { trackerWorkCopy, type TrackerWorkCopy } from './tracker-work.copy';

export type TrackerDraftField =
  | 'resource_id'
  | 'query'
  | 'project_ref'
  | 'epic_ref'
  | 'cycle_ref'
  | 'bug_label'
  | 'acceptance_field';

export type TrackerDraft = Readonly<Record<TrackerDraftField, string>>;

/** The optional filter members each provider reads; nothing else is sent. */
export const TRACKER_FILTER_FIELDS = {
  jira_cloud: ['project_ref', 'epic_ref', 'query', 'acceptance_field'],
  linear: ['project_ref', 'cycle_ref', 'bug_label'],
} as const satisfies Readonly<Record<TrackerProviderId, readonly TrackerDraftField[]>>;

const EMPTY_DRAFT: TrackerDraft = {
  resource_id: '',
  query: '',
  project_ref: '',
  epic_ref: '',
  cycle_ref: '',
  bug_label: '',
  acceptance_field: '',
};

export type TrackerImportAction = 'preview' | 'more' | 'import' | 'continue';

export interface TrackerImportFailure {
  readonly action: TrackerImportAction;
  readonly refusal: TrackerRefusal;
  /** The body member a 422 named, when it is one the form shows. */
  readonly field: TrackerDraftField | null;
}

export interface TrackerImportTotals {
  readonly read: number;
  readonly created: number;
  readonly updated: number;
  readonly unchanged: number;
  readonly skipped: number;
  readonly trackerItems: number;
  readonly parentsUnresolved: number;
}

/** Counts across a run and its continuations, with how the latest page ended. */
export interface TrackerImportOutcome extends TrackerImportTotals {
  readonly partial: boolean;
  readonly stopReason: TrackerImportResponse['stop_reason'];
  readonly nextCursor: string | null;
}

export type TrackerImportTone = 'success' | 'warning';

/** A run that stopped early or skipped issues never reads as a success. */
export function importVerdict(
  outcome: TrackerImportOutcome,
  copy: TrackerWorkCopy,
): { readonly tone: TrackerImportTone; readonly title: string; readonly reason: string | null } {
  const result = copy.result;
  if (outcome.partial) {
    const reason = outcome.stopReason === null ? undefined : result.reasons[outcome.stopReason];
    return { tone: 'warning', title: result.stopped, reason: reason ?? result.stopOther };
  }
  if (outcome.skipped > 0) {
    return { tone: 'warning', title: result.finishedSkips, reason: null };
  }
  return { tone: 'success', title: result.finished, reason: null };
}

export function importFailureMessage(failure: TrackerImportFailure, copy: TrackerWorkCopy): string {
  switch (failure.refusal.kind) {
    case 'unavailable':
      return copy.error.unavailable;
    case 'not_offered':
      return copy.form.notOffered;
    case 'invalid_filter':
    case 'too_large':
      return copy.error.refusedFilter;
    case 'provider_unavailable':
      return copy.error.notSetUp;
    case 'forbidden':
      return copy.error.forbidden;
    case 'throttled':
      return copy.error.throttled;
    default:
      return copy.error.other;
  }
}

function addPage(
  total: TrackerImportTotals | null,
  page: TrackerImportResponse,
): TrackerImportOutcome {
  return {
    read: (total?.read ?? 0) + page.issues_read,
    created: (total?.created ?? 0) + page.requirements_created,
    updated: (total?.updated ?? 0) + page.requirements_updated,
    unchanged: (total?.unchanged ?? 0) + page.issues_unchanged,
    skipped: (total?.skipped ?? 0) + page.skipped,
    trackerItems: (total?.trackerItems ?? 0) + page.tracker_items,
    parentsUnresolved: (total?.parentsUnresolved ?? 0) + page.parents_unresolved,
    partial: page.partial,
    stopReason: page.stop_reason,
    nextCursor: page.next_cursor,
  };
}

function namedField(error: unknown): TrackerDraftField | null {
  if (!isApiRequestError(error)) return null;
  const name = error.error.details[0]?.path?.replace(/^\//, '');
  return Object.keys(EMPTY_DRAFT).find((key): key is TrackerDraftField => key === name) ?? null;
}

interface ImportState {
  readonly provider: TrackerProviderId;
  readonly open: boolean;
  readonly resources: TrackerResourceResponse['resources'] | null;
  readonly resourcesLoading: boolean;
  readonly resourcesFailure: TrackerRefusal | null;
  readonly draft: TrackerDraft;
  /** Preview was asked for without a site or team. */
  readonly resourceMissing: boolean;
  readonly preview: TrackerImportPreviewResponse | null;
  readonly result: TrackerImportOutcome | null;
  readonly pending: TrackerImportAction | null;
  readonly failure: TrackerImportFailure | null;
}

const EMPTY_STATE: ImportState = {
  provider: 'jira_cloud',
  open: false,
  resources: null,
  resourcesLoading: false,
  resourcesFailure: null,
  draft: EMPTY_DRAFT,
  resourceMissing: false,
  preview: null,
  result: null,
  pending: null,
  failure: null,
};

export type TrackerFocusTarget =
  | 'section'
  | 'preview'
  | 'result'
  | 'preview-button'
  | 'more-button'
  | 'import-button'
  | 'continue-button';

/** The import form, preview and result of one connection. */
export const TrackerImportStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(TrackerDataService),
    wait: createRetryAfterWait(),
    io: {
      link: null as TrackerWorkLink | null,
      abort: new AbortController(),
      resources: new AbortController(),
      /** The filter the shown preview and result belong to. */
      body: null as TrackerImportRequest | null,
      /** Not state: the view that renders the target reads and clears it once. */
      focus: null as TrackerFocusTarget | null,
    },
  })),
  withComputed((store) => ({
    copy: computed(() => trackerWorkCopy(store.provider())),
    importing: computed(() => store.pending() === 'import' || store.pending() === 'continue'),
    blocked: computed(() => store.pending() !== null || !store.wait.ready()),
    waiting: computed(() => !store.wait.ready()),
  })),
  withMethods((store) => {
    function cancel(): void {
      store.io.abort.abort();
      store.io.abort = new AbortController();
      store.wait.clear();
    }

    /** `not_found` and a spent grant mean the card is out of date. */
    function reportStale(refusal: TrackerRefusal): void {
      if (refusal.kind === 'reauth_required' || refusal.kind === 'not_found') {
        store.io.link?.stale();
      }
    }

    function fail(action: TrackerImportAction, error: unknown): void {
      const refusal = trackerRefusalOf(error);
      if (!refusal) throw error;
      patchState(store, { pending: null });
      if (refusal.kind === 'session_expired') return;
      const failure = { action, refusal, field: namedField(error) };
      patchState(store, { failure });
      store.wait.start(refusal.retryAfterSeconds);
      // The retry-after panel speaks for itself; a second live message would repeat it.
      if (refusal.kind !== 'throttled') {
        store.io.link?.announce(importFailureMessage(failure, store.copy()));
      }
      reportStale(refusal);
    }

    /** Runs one request of the current filter; an answer for a discarded filter is dropped. */
    async function request<T>(
      action: TrackerImportAction,
      call: (link: TrackerWorkLink, signal: AbortSignal) => Promise<T>,
      done: (value: T) => void,
    ): Promise<void> {
      const link = store.io.link;
      if (!link || store.blocked()) return;
      cancel();
      const { signal } = store.io.abort;
      link.announce('');
      patchState(store, { pending: action, failure: null });
      try {
        const value = await call(link, signal);
        if (signal.aborted) return;
        patchState(store, { pending: null });
        done(value);
      } catch (error: unknown) {
        if (signal.aborted) return;
        fail(action, error);
      }
      // Even a refused import may have written some issues.
      if (action === 'import' || action === 'continue') link.imported();
    }

    function filterBody(): TrackerImportRequest {
      const draft = store.draft();
      const body: TrackerImportRequest = { resource_id: draft.resource_id };
      for (const field of TRACKER_FILTER_FIELDS[store.provider()]) {
        const value = draft[field].trim();
        if (value !== '') body[field] = value;
      }
      return body;
    }

    function showResult(outcome: TrackerImportOutcome): void {
      store.io.focus = 'result';
      patchState(store, { result: outcome });
      const link = store.io.link;
      link?.announce(importVerdict(outcome, store.copy()).title);
      if (outcome.stopReason === 'unauthorized') link?.stale();
    }

    function runImport(action: 'import' | 'continue'): Promise<void> {
      const body = store.io.body;
      const previous = store.result();
      const cursor = action === 'continue' ? (previous?.nextCursor ?? null) : null;
      if (!body || (action === 'continue' && cursor === null)) return Promise.resolve();
      if (action === 'import') patchState(store, { result: null });
      return request(
        action,
        (link, signal) =>
          store.data.importIssues(
            link.projectId,
            link.connectionId,
            cursor === null ? body : { ...body, cursor },
            signal,
          ),
        (page) => showResult(addPage(action === 'continue' ? previous : null, page)),
      );
    }

    async function loadResources(): Promise<void> {
      const link = store.io.link;
      if (!link) return;
      store.io.resources.abort();
      store.io.resources = new AbortController();
      const { signal } = store.io.resources;
      patchState(store, { resourcesLoading: true, resourcesFailure: null });
      link.announce(store.copy().form.loadingResources);
      try {
        const { resources } = await store.data.listResources(
          link.projectId,
          link.connectionId,
          signal,
        );
        if (signal.aborted) return;
        const only = resources.length === 1 ? resources[0]?.id : undefined;
        patchState(store, {
          resources,
          resourcesLoading: false,
          draft: { ...store.draft(), resource_id: only ?? store.draft().resource_id },
        });
        link.announce(resources.length === 0 ? store.copy().form.noResources : '');
      } catch (error: unknown) {
        if (signal.aborted) return;
        const refusal = trackerRefusalOf(error);
        if (!refusal) throw error;
        patchState(store, { resourcesLoading: false });
        if (refusal.kind === 'session_expired') return;
        patchState(store, { resourcesFailure: refusal });
        store.wait.start(refusal.retryAfterSeconds);
        link.announce(
          importFailureMessage({ action: 'preview', refusal, field: null }, store.copy()),
        );
        reportStale(refusal);
      }
    }

    return {
      bind(link: TrackerWorkLink): void {
        const current = store.io.link;
        store.io.link = link;
        if (current?.projectId === link.projectId && current.connectionId === link.connectionId) {
          return;
        }
        cancel();
        store.io.resources.abort();
        store.io.body = null;
        store.io.focus = null;
        patchState(store, { ...EMPTY_STATE, provider: link.provider });
      },
      openForm(): void {
        if (store.open()) return;
        store.io.focus = 'section';
        patchState(store, { open: true });
        void loadResources();
      },
      retryResources(): void {
        if (store.wait.ready()) void loadResources();
      },
      /** Any change to the filter discards the preview and the result it produced. */
      edit(field: TrackerDraftField, value: string): void {
        if (store.importing() || store.draft()[field] === value) return;
        cancel();
        store.io.body = null;
        patchState(store, {
          draft: { ...store.draft(), [field]: value },
          resourceMissing: false,
          preview: null,
          result: null,
          pending: null,
          failure: null,
        });
      },
      requestPreview(): Promise<void> {
        if (store.blocked()) return Promise.resolve();
        if (store.draft().resource_id === '') {
          patchState(store, { resourceMissing: true });
          store.io.link?.announce(store.copy().form.chooseResource);
          return Promise.resolve();
        }
        const body = filterBody();
        store.io.body = body;
        patchState(store, { preview: null, result: null });
        return request(
          'preview',
          (link, signal) =>
            store.data.previewImport(link.projectId, link.connectionId, body, signal),
          (preview) => {
            store.io.focus = 'preview';
            patchState(store, { preview });
            const empty = preview.items.length === 0 && preview.next_cursor === null;
            store.io.link?.announce(
              empty ? store.copy().preview.empty : store.copy().preview.previewTitle,
            );
          },
        );
      },
      showMore(): Promise<void> {
        const body = store.io.body;
        const shown = store.preview();
        const cursor = shown?.next_cursor;
        if (!body || !shown || !cursor) return Promise.resolve();
        return request(
          'more',
          (link, signal) =>
            store.data.previewImport(
              link.projectId,
              link.connectionId,
              { ...body, cursor },
              signal,
            ),
          (page) => {
            // The button leaves with the last page, so focus goes back to the heading.
            if (page.next_cursor === null) store.io.focus = 'preview';
            patchState(store, {
              preview: { items: [...shown.items, ...page.items], next_cursor: page.next_cursor },
            });
          },
        );
      },
      runImport: (): Promise<void> => runImport('import'),
      continueImport: (): Promise<void> => runImport('continue'),
      /** Repeats the action a rate-limited request belonged to; its button unmounts, so refocus. */
      retry(): Promise<void> {
        const action = store.failure()?.action;
        if (action === undefined) return Promise.resolve();
        store.io.focus = `${action}-button`;
        switch (action) {
          case 'preview':
            return this.requestPreview();
          case 'more':
            return this.showMore();
          case 'import':
            return runImport('import');
          case 'continue':
            return runImport('continue');
        }
      },
      takeFocus(target: TrackerFocusTarget): boolean {
        if (store.io.focus !== target) return false;
        store.io.focus = null;
        return true;
      },
    };
  }),
  withHooks({
    onDestroy: (store) => {
      store.io.abort.abort();
      store.io.resources.abort();
      store.wait.clear();
    },
  }),
);
