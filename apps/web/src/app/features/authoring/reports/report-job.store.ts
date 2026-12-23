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
import type { TestReportJobDto } from '@evidgate/sdk';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { clampTimerDelay } from '../../../shared/time/timer-delay';
import { REPORT_JOB_COPY as copy } from './report-job.copy';
import { blockedKind, type BlockedKind } from './report-picker.store';

export const FAST_POLL_MS = 2_000;
export const SLOW_POLL_MS = 10_000;
export const SLOW_AFTER_MS = 30_000;
export const STOP_AFTER_MS = 300_000;

interface JobState {
  readonly projectId: string | null;
  readonly jobId: string | null;
  readonly job: TestReportJobDto | null;
  /** The last poll failure; the last known job state stays on screen. */
  readonly error: ApiError | null;
  /** Polling stopped after five minutes without a final state. */
  readonly stalled: boolean;
  readonly denied: BlockedKind | null;
  /** Set when a new job was just accepted, so its card takes focus once. */
  readonly focusRequested: boolean;
}

const EMPTY_STATE: JobState = {
  projectId: null,
  jobId: null,
  job: null,
  error: null,
  stalled: false,
  denied: null,
  focusRequested: false,
};

const isFinal = (job: TestReportJobDto): boolean =>
  job.state === 'complete' || job.state === 'failed';

function headlineOf(job: TestReportJobDto): string {
  switch (job.state) {
    case 'pending':
      return copy.pending;
    case 'running':
      return copy.running;
    case 'retry':
      return copy.retry;
    case 'complete':
      return copy.complete;
    case 'failed':
      return job.failure_reason === 'report_too_large' ? copy.tooLarge : copy.buildFailed;
  }
}

/** Follows one report job: 2 s, then 10 s after 30 s, stopping after five minutes. */
export const ReportJobStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(ReportsDataService),
    wait: createRetryAfterWait(),
    io: {
      abort: new AbortController(),
      timer: null as ReturnType<typeof setTimeout> | null,
      startedAt: 0,
    },
  })),
  withComputed((store) => ({
    headline: computed(() => {
      if (store.stalled()) return copy.stalled;
      const job = store.job();
      return job ? headlineOf(job) : '';
    }),
    waiting: computed(() => !store.wait.ready()),
  })),
  withMethods((store) => {
    function cancel(): void {
      if (store.io.timer !== null) clearTimeout(store.io.timer);
      store.io.timer = null;
      store.io.abort.abort();
      store.io.abort = new AbortController();
    }

    function schedule(minimumMs: number): void {
      const elapsed = Date.now() - store.io.startedAt;
      const interval = elapsed < SLOW_AFTER_MS ? FAST_POLL_MS : SLOW_POLL_MS;
      const delay = clampTimerDelay(Math.max(interval, minimumMs));
      if (elapsed + delay > STOP_AFTER_MS) {
        patchState(store, { stalled: true });
        return;
      }
      store.io.timer = setTimeout(() => void poll(), delay);
    }

    async function poll(): Promise<void> {
      const projectId = store.projectId();
      const jobId = store.jobId();
      if (!projectId || !jobId) return;
      cancel();
      const { signal } = store.io.abort;
      try {
        const job = await store.data.getJob(projectId, jobId, signal);
        if (signal.aborted) return;
        patchState(store, { job, error: null });
        if (!isFinal(job)) schedule(0);
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        fail(error.error);
      }
    }

    function fail(error: ApiError): void {
      const denied = blockedKind(error);
      if (denied) {
        patchState(store, { denied });
        return;
      }
      if (error.kind === 'unauthenticated') return;
      patchState(store, { error });
      store.wait.start(error.retryAfterSeconds);
      // A busy server is polled again on its own once its Retry-After wait is over.
      if (error.kind === 'rate_limited' || error.kind === 'unavailable') {
        schedule((error.retryAfterSeconds ?? 0) * 1000);
      }
    }

    function start(): void {
      store.io.startedAt = Date.now();
      patchState(store, { stalled: false });
      void poll();
    }

    const reset = (projectId: string | null, jobId: string | null): void => {
      cancel();
      store.wait.clear();
      patchState(store, {
        ...EMPTY_STATE,
        projectId,
        jobId,
        focusRequested: store.focusRequested(),
      });
    };

    return {
      watch(projectId: string, jobId: string): void {
        if (store.projectId() === projectId && store.jobId() === jobId) return;
        reset(projectId, jobId);
        start();
      },
      stop(): void {
        if (store.jobId() !== null) reset(null, null);
      },
      checkAgain(): void {
        if (!store.wait.ready()) return;
        start();
      },
      requestFocus(): void {
        patchState(store, { focusRequested: true });
      },
      takeFocus(): void {
        patchState(store, { focusRequested: false });
      },
    };
  }),
  withHooks({
    onDestroy: (store) => {
      if (store.io.timer !== null) clearTimeout(store.io.timer);
      store.io.abort.abort();
      store.wait.clear();
    },
  }),
);
