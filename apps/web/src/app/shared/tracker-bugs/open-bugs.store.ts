// The open bugs of one test case, shared by the manual and the automated case view. Each view
// provides the store and names its case; everything resets when that case changes.
import {
  computed,
  inject,
  linkedSignal,
  resource,
  signal,
  type Signal,
  type WritableSignal,
} from '@angular/core';
import { signalStore, withHooks, withMethods, withProps } from '@ngrx/signals';
import type { TrackerBugDto, TrackerItemLinkDto } from '@evidgate/sdk';
import {
  bugLinkRefusalOf,
  linkRequest,
  TrackerBugsDataService,
  type BugLinkRefusal,
  type BugTarget,
} from '../../core/data/tracker-bugs-data.service';
import { isApiRequestError } from '../../core/http/api-error';
import { KeyedIntent } from '../../core/http/keyed-intent';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../ui/narrow';

export const BUGS_READ = 'authoring:read';
export const BUGS_WRITE = 'authoring:write';
export const BUG_PAGE_SIZE = 20;
export const BUG_SEARCH_DELAY_MS = 250;

export type BugNotice = 'linked' | 'linked_closed' | 'unlinked' | 'already_removed';

export interface BugPickerState {
  readonly open: boolean;
  readonly term: string;
  readonly rows: readonly TrackerBugDto[];
  readonly cursor: string | null;
  readonly status: 'loading' | 'ready' | 'error';
  readonly more: 'idle' | 'loading' | 'error';
  readonly error: Error | null;
}

interface BugUiState {
  readonly picker: BugPickerState;
  readonly linkingId: string | null;
  readonly confirming: TrackerItemLinkDto | null;
  readonly unlinking: boolean;
  readonly refusal: BugLinkRefusal | null;
  readonly notice: BugNotice | null;
}

const CLOSED_PICKER: BugPickerState = {
  open: false,
  term: '',
  rows: [],
  cursor: null,
  status: 'loading',
  more: 'idle',
  error: null,
};

const IDLE: BugUiState = {
  picker: CLOSED_PICKER,
  linkingId: null,
  confirming: null,
  unlinking: false,
  refusal: null,
  notice: null,
};

function sameTarget(a: BugTarget | undefined, b: BugTarget | undefined): boolean {
  return (
    a === b ||
    (!!a && !!b && a.projectId === b.projectId && a.kind === b.kind && a.caseId === b.caseId)
  );
}

function patch(ui: WritableSignal<BugUiState>, next: Partial<BugUiState>): void {
  ui.update((state) => ({ ...state, ...next }));
}

function patchPicker(ui: WritableSignal<BugUiState>, next: Partial<BugPickerState>): void {
  ui.update((state) => ({ ...state, picker: { ...state.picker, ...next } }));
}

export const OpenBugsStore = signalStore(
  withProps(() => {
    const data = inject(TrackerBugsDataService);
    const session = inject(SessionStore);
    const viewport = inject(NarrowMutationPolicy);
    const source = signal<Signal<BugTarget | null> | null>(null);
    const canRead = computed(() => session.has(BUGS_READ));
    const canWrite = computed(() => canRead() && session.has(BUGS_WRITE));
    const target = computed(() => (canRead() ? (source()?.() ?? undefined) : undefined), {
      equal: sameTarget,
    });
    const links = resource({
      params: target,
      loader: ({ params, abortSignal }) => data.listLinks(params, abortSignal),
    });
    const ui = linkedSignal({ source: target, computation: (): BugUiState => IDLE });
    const items = computed(() => (links.hasValue() ? links.value().items : []));
    return {
      data,
      viewport,
      source,
      target,
      links,
      ui,
      items,
      canRead,
      canChange: computed(() => canWrite() && viewport.canMutate()),
      narrowBlocked: computed(() => canWrite() && !viewport.canMutate()),
      hasMore: computed(() => links.hasValue() && links.value().has_more),
      linkedIds: computed(() => new Set(items().map((item) => item.bug.tracker_item_id))),
      status: computed(() => {
        if (links.hasValue()) return 'ready' as const;
        return links.error() ? ('error' as const) : ('loading' as const);
      }),
      intent: new KeyedIntent(),
      search: { timer: undefined as number | undefined, abort: new AbortController() },
    };
  }),
  withMethods((store) => {
    const stopSearch = (): void => {
      window.clearTimeout(store.search.timer);
      store.search.abort.abort();
      store.search.abort = new AbortController();
    };

    /** A null cursor starts the list again; otherwise the next page is appended. */
    async function loadCandidates(cursor: string | null): Promise<void> {
      const target = store.target();
      if (!target || !store.ui().picker.open) return;
      stopSearch();
      const { signal } = store.search.abort;
      const q = store.ui().picker.term.trim();
      patchPicker(
        store.ui,
        cursor === null
          ? { status: 'loading', rows: [], cursor: null, more: 'idle', error: null }
          : { more: 'loading' },
      );
      try {
        const page = await store.data.listBugs(
          target.projectId,
          { limit: BUG_PAGE_SIZE, ...(q ? { q } : {}), ...(cursor ? { cursor } : {}) },
          signal,
        );
        if (signal.aborted) return;
        patchPicker(store.ui, {
          status: 'ready',
          more: 'idle',
          rows: cursor === null ? page.items : [...store.ui().picker.rows, ...page.items],
          cursor: page.next_cursor ?? null,
        });
      } catch (cause) {
        if (signal.aborted) return;
        if (!isApiRequestError(cause)) throw cause;
        const failed: Partial<BugPickerState> =
          cursor === null ? { status: 'error', error: cause } : { more: 'error' };
        patchPicker(store.ui, failed);
      }
    }

    return { stopSearch, loadCandidates };
  }),
  withMethods((store) => ({
    connect(next: Signal<BugTarget | null>): void {
      store.source.set(next);
    },
    retry(): void {
      store.links.reload();
    },
    openPicker(): void {
      if (!store.canChange()) return;
      patch(store.ui, { picker: { ...CLOSED_PICKER, open: true }, refusal: null, notice: null });
      void store.loadCandidates(null);
    },
    closePicker(): void {
      store.stopSearch();
      patch(store.ui, { picker: CLOSED_PICKER });
    },
    searchFor(term: string): void {
      store.stopSearch();
      patchPicker(store.ui, { term, status: 'loading', rows: [], cursor: null, more: 'idle' });
      store.search.timer = window.setTimeout(
        () => void store.loadCandidates(null),
        BUG_SEARCH_DELAY_MS,
      );
    },
    reloadCandidates(): void {
      void store.loadCandidates(null);
    },
    loadMore(): Promise<void> {
      const { cursor, more } = store.ui().picker;
      return cursor === null || more === 'loading'
        ? Promise.resolve()
        : store.loadCandidates(cursor);
    },
  })),
  withMethods((store) => ({
    /** True when the link exists now, so the view may move focus. */
    async link(bug: TrackerBugDto): Promise<boolean> {
      const target = store.target();
      if (!target || store.ui().linkingId !== null) return false;
      if (!store.canChange() || !store.viewport.allowsMutation()) return false;
      const body = linkRequest(target, bug.tracker_item_id);
      patch(store.ui, { linkingId: bug.tracker_item_id, refusal: null, notice: null });
      try {
        await store.data.createLink(target.projectId, body, store.intent.keyFor(body));
        store.intent.settle(null);
        if (!sameTarget(target, store.target())) return false;
        store.stopSearch();
        // A closed bug is linked but not listed, so the notice has to say why nothing appeared.
        patch(store.ui, {
          linkingId: null,
          picker: CLOSED_PICKER,
          notice: bug.is_open === false ? 'linked_closed' : 'linked',
        });
        store.links.reload();
        return true;
      } catch (cause) {
        const refusal = bugLinkRefusalOf(cause);
        if (refusal === null || !isApiRequestError(cause)) throw cause;
        store.intent.settle(cause.error);
        if (!sameTarget(target, store.target())) return false;
        patch(store.ui, { linkingId: null, refusal });
        if (refusal === 'already_linked') store.links.reload();
        if (refusal === 'bug_not_found' || refusal === 'not_a_bug') void store.loadCandidates(null);
        return false;
      }
    },
  })),
  withMethods((store) => ({
    askUnlink(link: TrackerItemLinkDto): void {
      if (store.canChange()) patch(store.ui, { confirming: link, refusal: null, notice: null });
    },
    cancelUnlink(): void {
      if (!store.ui().unlinking) patch(store.ui, { confirming: null, refusal: null });
    },
    /** True when the link is gone, so the view may move focus. */
    async unlink(): Promise<boolean> {
      const target = store.target();
      const link = store.ui().confirming;
      if (!target || !link || store.ui().unlinking) return false;
      if (!store.canChange() || !store.viewport.allowsMutation()) return false;
      patch(store.ui, { unlinking: true, refusal: null });
      const done = (notice: BugNotice): true => {
        patch(store.ui, { unlinking: false, confirming: null, notice });
        store.links.reload();
        return true;
      };
      try {
        const key = store.intent.keyFor({ unlink: link.link_id });
        await store.data.deleteLink(target.projectId, link.link_id, key);
        store.intent.settle(null);
        return sameTarget(target, store.target()) && done('unlinked');
      } catch (cause) {
        const refusal = bugLinkRefusalOf(cause);
        if (refusal === null || !isApiRequestError(cause)) throw cause;
        store.intent.settle(cause.error);
        if (!sameTarget(target, store.target())) return false;
        // Someone else removed it first; the outcome the caller asked for already holds.
        if (refusal === 'link_not_found') return done('already_removed');
        patch(store.ui, { unlinking: false, refusal });
        return false;
      }
    },
  })),
  withHooks({
    onDestroy: (store) => store.stopSearch(),
  }),
);

export type OpenBugs = InstanceType<typeof OpenBugsStore>;
