// Follows one generation run: polls the detail route while queued or running, honours
// Retry-After, pauses while the tab is hidden, stops on route leave, on a terminal state and
// after 15 minutes ("still running", manual refresh). One polite announcement changes only on a
// state or stage transition; identical polls stay silent.
import { DOCUMENT } from '@angular/common';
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
import type { CancelGenerationResponse, GenerationDetailDto } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { clampTimerDelay } from '../../../shared/time/timer-delay';
import { blockingOf, isLiveState, type Blocking } from './generation-models';
import {
  generationAnnouncement,
  transitionKey,
  type GenerationLocale,
} from './generation-messages';

export const RUN_FAST_POLL_MS = 2_000;
export const RUN_SLOW_POLL_MS = 10_000;
export const RUN_SLOW_AFTER_MS = 30_000;
export const RUN_STILL_AFTER_MS = 15 * 60_000;

export interface RunConfig {
  readonly locale?: GenerationLocale;
  readonly canGenerate?: boolean;
  readonly narrow?: boolean;
}

interface RunState {
  readonly projectId: string | null;
  readonly runId: string | null;
  readonly locale: GenerationLocale;
  readonly canGenerate: boolean;
  readonly narrow: boolean;
  readonly detail: GenerationDetailDto | null;
  readonly etag: string | null;
  readonly error: ApiError | null;
  readonly stillRunning: boolean;
  readonly canceling: boolean;
  readonly cancelError: ApiError | null;
  readonly cancelRefusal: Blocking | null;
  /** The last cancel found the run already finished, so nothing was canceled. */
  readonly cancelUnchanged: boolean;
  /** The localized transition line; empty until the first read. */
  readonly announcement: string;
}

const EMPTY_STATE: RunState = {
  projectId: null,
  runId: null,
  locale: 'vi',
  canGenerate: false,
  narrow: false,
  detail: null,
  etag: null,
  error: null,
  stillRunning: false,
  canceling: false,
  cancelError: null,
  cancelRefusal: null,
  cancelUnchanged: false,
  announcement: '',
};

function isTerminal(detail: GenerationDetailDto | null): boolean {
  return detail !== null && !isLiveState(detail.state);
}

export const GenerationRunStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(AuthoringGenerationDataService),
    doc: inject(DOCUMENT),
    wait: createRetryAfterWait(),
    // Apart from `wait`: a successful poll clears that one.
    cancelWait: createRetryAfterWait(),
    io: {
      timer: undefined as ReturnType<typeof setTimeout> | undefined,
      abort: new AbortController(),
      cancelAbort: new AbortController(),
      startedAt: 0,
      nextDueAt: null as number | null,
      lastAnnouncement: '',
      epoch: 0,
      cancelIntent: new KeyedIntent(),
      listening: false,
    },
  })),
  withComputed((store) => {
    const live = computed(() => {
      const detail = store.detail();
      return detail !== null && isLiveState(detail.state);
    });
    return {
      watching: computed(() => store.runId() !== null),
      live,
      waiting: computed(() => !store.wait.ready()),
      cancelWaiting: computed(() => !store.cancelWait.ready()),
      canCancel: computed(
        () =>
          store.canGenerate() &&
          !store.narrow() &&
          !store.canceling() &&
          !store.cancelUnchanged() &&
          live() &&
          store.projectId() !== null &&
          store.runId() !== null,
      ),
    };
  }),
  withMethods((store) => {
    const now = (): number => Date.now();

    function clearTimer(): void {
      clearTimeout(store.io.timer);
      store.io.timer = undefined;
    }

    function abortRead(): void {
      store.io.abort.abort();
      store.io.abort = new AbortController();
    }

    function cancelPolling(): void {
      clearTimer();
      abortRead();
      store.io.nextDueAt = null;
    }

    function announce(detail: GenerationDetailDto): void {
      const key = transitionKey(detail);
      if (key === store.io.lastAnnouncement) return;
      store.io.lastAnnouncement = key;
      patchState(store, { announcement: generationAnnouncement(detail, store.locale()) });
    }

    function scheduleAt(delayMs: number): void {
      clearTimer();
      const delay = Math.max(0, clampTimerDelay(delayMs));
      store.io.nextDueAt = now() + delay;
      store.io.timer = setTimeout(() => void poll(), delay);
    }

    function scheduleNext(minimumMs: number): void {
      if (store.runId() === null || isTerminal(store.detail())) return;
      const elapsed = now() - store.io.startedAt;
      const interval = elapsed < RUN_SLOW_AFTER_MS ? RUN_FAST_POLL_MS : RUN_SLOW_POLL_MS;
      const delay = clampTimerDelay(Math.max(interval, minimumMs));
      if (elapsed + delay > RUN_STILL_AFTER_MS) {
        clearTimer();
        store.io.nextDueAt = null;
        patchState(store, { stillRunning: true });
        return;
      }
      scheduleAt(delay);
    }

    function fail(error: ApiError, signal: AbortSignal): void {
      if (signal.aborted) return;
      patchState(store, { error });
      if (error.kind === 'rate_limited' || error.kind === 'unavailable') {
        store.wait.start(error.retryAfterSeconds);
      }
      if (
        error.retryable ||
        error.kind === 'rate_limited' ||
        error.kind === 'unavailable' ||
        error.kind === 'network' ||
        error.kind === 'timeout'
      ) {
        scheduleNext((error.retryAfterSeconds ?? 0) * 1000);
      }
    }

    async function poll(): Promise<void> {
      const projectId = store.projectId();
      const runId = store.runId();
      if (projectId === null || runId === null) return;
      if (store.doc.hidden) {
        clearTimer();
        return;
      }
      const epoch = store.io.epoch;
      clearTimer();
      store.io.nextDueAt = null;
      abortRead();
      const signal = store.io.abort.signal;
      try {
        const read = await store.data.read(projectId, runId, signal);
        if (signal.aborted || epoch !== store.io.epoch) return;
        patchState(store, {
          detail: read.detail,
          etag: read.etag,
          error: null,
          stillRunning: false,
        });
        announce(read.detail);
        if (!isLiveState(read.detail.state)) {
          store.wait.clear();
          return;
        }
        const retryMs = (read.retryAfterSeconds ?? 0) * 1000;
        if (read.retryAfterSeconds !== null) store.wait.start(read.retryAfterSeconds);
        else store.wait.clear();
        scheduleNext(retryMs);
      } catch (error) {
        if (signal.aborted || epoch !== store.io.epoch) return;
        if (!isApiRequestError(error)) throw error;
        fail(error.error, signal);
      }
    }

    function onVisibility(): void {
      if (store.io.epoch === 0) return;
      if (store.doc.hidden) {
        clearTimer();
        abortRead();
        return;
      }
      if (store.runId() === null || isTerminal(store.detail()) || store.stillRunning()) return;
      const due = store.io.nextDueAt;
      if (due !== null && due > now()) scheduleAt(due - now());
      else void poll();
    }

    function start(): void {
      store.io.startedAt = now();
      store.io.nextDueAt = null;
      store.wait.clear();
      patchState(store, { stillRunning: false, error: null });
      void poll();
    }

    function reset(): void {
      store.io.epoch += 1;
      cancelPolling();
      store.io.cancelIntent.settle(null);
      store.io.lastAnnouncement = '';
      store.wait.clear();
      store.cancelWait.clear();
      patchState(store, {
        ...EMPTY_STATE,
        locale: store.locale(),
        canGenerate: store.canGenerate(),
        narrow: store.narrow(),
      });
    }

    function stopListening(): void {
      if (!store.io.listening) return;
      store.io.listening = false;
      store.doc.removeEventListener('visibilitychange', onVisibility);
    }

    return {
      configure(options: RunConfig): void {
        patchState(store, {
          ...(options.locale === undefined ? {} : { locale: options.locale }),
          ...(options.canGenerate === undefined ? {} : { canGenerate: options.canGenerate }),
          ...(options.narrow === undefined ? {} : { narrow: options.narrow }),
        });
      },
      watch(projectId: string, runId: string): void {
        if (store.projectId() === projectId && store.runId() === runId) return;
        reset();
        if (!store.io.listening) {
          store.io.listening = true;
          store.doc.addEventListener('visibilitychange', onVisibility);
        }
        patchState(store, { projectId, runId });
        start();
      },
      stop(): void {
        reset();
        stopListening();
      },
      async refresh(): Promise<void> {
        if (store.projectId() === null || store.runId() === null) return;
        if (!store.wait.ready()) return;
        store.io.startedAt = now();
        patchState(store, { stillRunning: false });
        if (store.doc.hidden) return;
        await poll();
      },
      async cancel(): Promise<CancelGenerationResponse | null> {
        if (!store.canCancel()) {
          if (store.live() && (!store.canGenerate() || store.narrow())) {
            patchState(store, {
              cancelRefusal: !store.canGenerate()
                ? { kind: 'missing_generate_permission', code: null, retryAfterSeconds: null }
                : { kind: 'narrow_read_only', code: null, retryAfterSeconds: null },
            });
          }
          return null;
        }
        if (!store.cancelWait.ready()) return null;
        const projectId = store.projectId() ?? '';
        const runId = store.runId() ?? '';
        const key = store.io.cancelIntent.keyFor({ projectId, runId });
        const epoch = store.io.epoch;
        store.io.cancelAbort.abort();
        store.io.cancelAbort = new AbortController();
        patchState(store, { canceling: true, cancelError: null, cancelRefusal: null });
        try {
          const answer = await store.data.cancel(
            projectId,
            runId,
            key,
            store.io.cancelAbort.signal,
          );
          if (epoch !== store.io.epoch) return null;
          store.io.cancelIntent.settle(null);
          patchState(store, { canceling: false, cancelUnchanged: !answer.changed });
          const detail = store.detail();
          // A run that finished on its own has outputs and an outcome that the polled detail
          // lacks: keep it live and let the next read publish the whole result.
          if (detail !== null && (answer.state === 'canceled' || isLiveState(answer.state))) {
            const next = { ...detail, state: answer.state };
            patchState(store, { detail: next });
            announce(next);
            if (!isLiveState(answer.state)) {
              cancelPolling();
              store.wait.clear();
              store.io.epoch += 1;
            }
          }
          return answer;
        } catch (error) {
          if (epoch !== store.io.epoch) return null;
          if (!isApiRequestError(error)) throw error;
          store.io.cancelIntent.settle(error.error);
          store.cancelWait.start(error.error.retryAfterSeconds);
          patchState(store, {
            canceling: false,
            cancelError: error.error,
            cancelRefusal: error.error.retryable ? null : blockingOf(error.error),
          });
          return null;
        }
      },
      dispose(): void {
        store.io.epoch += 1;
        cancelPolling();
        store.io.cancelAbort.abort();
        stopListening();
        store.io.cancelIntent.settle(null);
        store.wait.clear();
        store.cancelWait.clear();
      },
    };
  }),
  withHooks({
    onDestroy: (store) => store.dispose(),
  }),
);
