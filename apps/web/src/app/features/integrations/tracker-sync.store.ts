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
  knownSyncReason,
  TrackerDataService,
  trackerRefusalOf,
  type TrackerProviderId,
  type TrackerRefusal,
  type TrackerSyncStatusDto,
} from '../../core/data/tracker-data.service';
import { createIntent, type Intent } from '../../core/http/intent';
import { createRetryAfterWait } from '../../core/http/retry';
import type { StatusTone } from '../../shared/ui/chips/status-pill.component';
import { clampTimerDelay } from '../../shared/time/timer-delay';
import { trackerWorkCopy, type TrackerWorkCopy } from './tracker-work.copy';

export const SYNC_FAST_POLL_MS = 2_000;
export const SYNC_SLOW_POLL_MS = 10_000;
export const SYNC_SLOW_AFTER_MS = 30_000;
/** The server's clock may trail ours: a finish this much before the send still counts as after it. */
const SENT_SKEW_MS = 5_000;

/** What the two stores of one card need from their host; the host owns outputs and live text. */
export interface TrackerWorkLink {
  readonly projectId: string;
  readonly connectionId: string;
  readonly provider: TrackerProviderId;
  /** False once the connection waits for a new consent. */
  readonly isActive: () => boolean;
  readonly announce: (text: string) => void;
  /** The connection the host shows is out of date; the host reports it once. */
  readonly stale: () => void;
  /** An import ran, so the sync status may have moved. */
  readonly imported: () => void;
}

export interface SyncLine {
  readonly tone: StatusTone;
  readonly label: string;
  readonly sentence: string;
  /** Which instant `next_sync_at` is: the next regular run or the next attempt. */
  readonly next: 'sync' | 'try';
}

const isBusy = (status: TrackerSyncStatusDto): boolean =>
  status.state === 'queued' || status.state === 'running';

export function isWaitingForProvider(status: TrackerSyncStatusDto, now = Date.now()): boolean {
  return (
    status.last_reason === 'throttled' &&
    status.next_sync_at !== null &&
    Date.parse(status.next_sync_at) > now
  );
}

function reasonSentence(status: TrackerSyncStatusDto, copy: TrackerWorkCopy): string {
  const reason = knownSyncReason(status.last_reason);
  return reason === null || reason === 'skipped_items'
    ? copy.syncReasons.failed
    : copy.syncReasons[reason];
}

/** The one status line of a sync status; the first matching row wins. */
export function syncLine(
  status: TrackerSyncStatusDto,
  copy: TrackerWorkCopy,
  reconnectFirst = false,
): SyncLine {
  const states = copy.sync.states;
  const line = (
    tone: StatusTone,
    state: { readonly label: string },
    sentence: string,
    next: SyncLine['next'] = 'try',
  ): SyncLine => ({ tone, label: state.label, sentence, next });
  if (status.state === 'queued') return line('info', states.queued, states.queued.sentence);
  if (status.state === 'running') return line('info', states.running, states.running.sentence);
  if (status.last_outcome === null) {
    const sentence = reconnectFirst ? states.never.reconnectSentence : states.never.sentence;
    return line('neutral', states.never, sentence, 'sync');
  }
  if (isWaitingForProvider(status)) {
    return line('warning', states.waiting, states.waiting.sentence);
  }
  if (status.last_outcome === 'completed') {
    if (status.last_reason === null) {
      return line('success', states.upToDate, states.upToDate.sentence, 'sync');
    }
    if (status.last_reason === 'skipped_items') {
      return line('warning', states.skips, states.skips.sentence, 'sync');
    }
  }
  if (status.last_outcome === 'failed') {
    return line('danger', states.failed, reasonSentence(status, copy));
  }
  const partial = `${reasonSentence(status, copy)} ${copy.sync.partialSuffix}`;
  return line('warning', states.partial, partial);
}

/** One `Sync now` send and the finish time shown when it went out. */
interface SyncAttempt {
  readonly sentAt: number;
  readonly finishedAt: string | null;
}

interface SyncState {
  readonly provider: TrackerProviderId;
  readonly status: TrackerSyncStatusDto | null;
  readonly loading: boolean;
  readonly loadFailed: boolean;
  /** `Sync now` is in flight. */
  readonly requesting: boolean;
  readonly notice: 'selection_required' | 'failed' | null;
}

const EMPTY_STATE: SyncState = {
  provider: 'jira_cloud',
  status: null,
  loading: false,
  loadFailed: false,
  requesting: false,
  notice: null,
};

/** Reads and polls the sync status of one connection: fast first, then slow, until destroyed. */
export const TrackerSyncStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(TrackerDataService),
    wait: createRetryAfterWait(),
    io: {
      link: null as TrackerWorkLink | null,
      read: new AbortController(),
      write: new AbortController(),
      timer: undefined as ReturnType<typeof setTimeout> | undefined,
      startedAt: 0,
      intent: null as Intent | null,
      /** The first send of the kept request, while a refused or lost one keeps its notice and key. */
      attempt: null as SyncAttempt | null,
    },
  })),
  withComputed((store) => {
    const copy = computed(() => trackerWorkCopy(store.provider()));
    return {
      copy,
      line: computed(() => {
        const status = store.status();
        return status ? syncLine(status, copy(), !(store.io.link?.isActive() ?? true)) : null;
      }),
      busy: computed(() => {
        const status = store.status();
        return store.requesting() || (status !== null && isBusy(status));
      }),
      waiting: computed(() => !store.wait.ready()),
    };
  }),
  withMethods((store) => {
    function cancelRead(): void {
      clearTimeout(store.io.timer);
      store.io.read.abort();
      store.io.read = new AbortController();
    }

    function schedule(minimumMs = 0): void {
      const elapsed = Date.now() - store.io.startedAt;
      const interval = elapsed < SYNC_SLOW_AFTER_MS ? SYNC_FAST_POLL_MS : SYNC_SLOW_POLL_MS;
      clearTimeout(store.io.timer);
      store.io.timer = setTimeout(
        () => void read(),
        clampTimerDelay(Math.max(interval, minimumMs)),
      );
    }

    /** Whether a status shows the run of this request, not an older one or the one before it. */
    function showsRequest(status: TrackerSyncStatusDto, attempt: SyncAttempt): boolean {
      if (isBusy(status)) return true;
      const finishedAt = status.last_finished_at ?? null;
      if (finishedAt === attempt.finishedAt) return false;
      const finished = finishedAt ? Date.parse(finishedAt) : Number.NaN;
      return finished >= attempt.sentAt - SENT_SKEW_MS;
    }

    /** Only a status that shows this request proves the run was queued: then drop the kept key. */
    function observeAttempt(status: TrackerSyncStatusDto): void {
      const attempt = store.io.attempt;
      if (attempt === null || !showsRequest(status, attempt)) return;
      store.io.attempt = null;
      store.io.intent = null;
      if (store.notice() !== null) patchState(store, { notice: null });
    }

    /** Shows a status, speaks a changed line unless quiet, and reports a grant that stopped working. */
    function apply(status: TrackerSyncStatusDto, quiet = false): void {
      const link = store.io.link;
      const previous = store.line();
      patchState(store, { status, loading: false, loadFailed: false });
      observeAttempt(status);
      const line = store.line();
      if (!quiet && link && line && previous && previous.sentence !== line.sentence) {
        link.announce(`${line.label}. ${line.sentence}`);
      }
      const reason = status.last_reason;
      if (link?.isActive() && (reason === 'unauthorized' || reason === 'needs_reauth')) {
        link.stale();
      }
    }

    function readFailed(refusal: TrackerRefusal): void {
      const link = store.io.link;
      patchState(store, { loading: false });
      if (refusal.kind === 'session_expired') return;
      patchState(store, { loadFailed: true });
      link?.announce(store.copy().sync.loadFailed);
      if (refusal.kind === 'not_found') {
        link?.stale();
        return;
      }
      // A read without Retry-After must not end a wait a refused sync or earlier read started.
      if (refusal.retryAfterSeconds !== null || store.wait.ready()) {
        store.wait.start(refusal.retryAfterSeconds);
      }
      const status = store.status();
      if (status && isBusy(status) && refusal.kind !== 'forbidden') {
        schedule((refusal.retryAfterSeconds ?? 0) * 1000);
      }
    }

    /** `afterRefusal` is the check that follows a refused sync: it never talks over that failure. */
    async function read(quiet = false, afterRefusal = false): Promise<void> {
      const link = store.io.link;
      if (!link) return;
      // The check that follows a refused sync starts its own poll pace.
      if (afterRefusal) store.io.startedAt = Date.now();
      cancelRead();
      const { signal } = store.io.read;
      try {
        const status = await store.data.getSyncStatus(link.projectId, link.connectionId, signal);
        if (signal.aborted) return;
        const attempt = store.io.attempt;
        const unrelated = afterRefusal && (attempt === null || !showsRequest(status, attempt));
        apply(status, quiet || unrelated);
        if (isBusy(status)) schedule();
      } catch (error: unknown) {
        if (signal.aborted) return;
        const refusal = trackerRefusalOf(error);
        if (!refusal) throw error;
        if (afterRefusal) patchState(store, { loading: false });
        else readFailed(refusal);
      }
    }

    function load(quiet = false): Promise<void> {
      store.io.startedAt = Date.now();
      patchState(store, { loading: store.status() === null, loadFailed: false });
      return read(quiet);
    }

    function requestFailed(refusal: TrackerRefusal): void {
      const link = store.io.link;
      patchState(store, { requesting: false });
      if (refusal.kind === 'session_expired') return;
      if (refusal.kind === 'reauth_required' || refusal.kind === 'not_found') {
        link?.stale();
        return;
      }
      const notice = refusal.kind === 'selection_required' ? 'selection_required' : 'failed';
      patchState(store, { notice });
      store.wait.start(refusal.retryAfterSeconds);
      const copy = store.copy().sync;
      link?.announce(notice === 'selection_required' ? copy.selectionRequired : copy.requestFailed);
      // The reads stopped for this request; a run already queued still needs its updates.
      const status = store.status();
      if (status && isBusy(status)) schedule();
    }

    return {
      bind(link: TrackerWorkLink): void {
        const current = store.io.link;
        store.io.link = link;
        if (current?.projectId === link.projectId && current.connectionId === link.connectionId) {
          return;
        }
        cancelRead();
        store.io.write.abort();
        store.io.write = new AbortController();
        store.io.intent = null;
        store.io.attempt = null;
        store.wait.clear();
        patchState(store, { ...EMPTY_STATE, provider: link.provider });
        void load();
      },
      /** `quiet` keeps a result already being announced from being talked over. */
      reload(quiet = false): void {
        // A pending `Sync now` answers with a newer status than a read started now.
        if (!store.requesting()) void load(quiet);
      },
      async syncNow(): Promise<void> {
        const link = store.io.link;
        if (!link || store.busy() || !store.wait.ready()) return;
        cancelRead();
        const { signal } = store.io.write;
        store.io.intent ??= createIntent();
        const attempt: SyncAttempt = {
          sentAt: Date.now(),
          finishedAt: store.status()?.last_finished_at ?? null,
        };
        link.announce('');
        patchState(store, { requesting: true, notice: null });
        try {
          const status = await store.data.requestSync(
            link.projectId,
            link.connectionId,
            store.io.intent.idempotencyKey,
            signal,
          );
          if (signal.aborted) return;
          store.io.intent = null;
          store.io.attempt = null;
          store.io.startedAt = Date.now();
          patchState(store, { requesting: false });
          apply(status);
          if (!isBusy(status) && isWaitingForProvider(status)) {
            link.announce(store.copy().sync.stillWaiting);
            return;
          }
          schedule();
        } catch (error: unknown) {
          if (signal.aborted) return;
          const refusal = trackerRefusalOf(error);
          if (!refusal) throw error;
          // Only a lost or busy answer may have queued the run: that retry keeps the key.
          const retryable = ['network', 'unavailable', 'throttled'].includes(refusal.kind);
          if (!retryable) {
            store.io.intent = null;
            store.io.attempt = null;
          } else {
            // A retry reuses the key, so it keeps the first send's attempt as the one to match.
            store.io.attempt ??= attempt;
          }
          requestFailed(refusal);
          // A lost answer may still have queued the run; a throttled one was refused outright.
          if (retryable && refusal.kind !== 'throttled') void read(false, true);
        }
      },
    };
  }),
  withHooks({
    onDestroy: (store) => {
      clearTimeout(store.io.timer);
      store.io.read.abort();
      store.io.write.abort();
      store.wait.clear();
    },
  }),
);
