// Follows the first run that was not canceled while the sample step is on screen. It reads only;
// nothing here creates a run. One read at a time, at the shared poll cadence, and no more once the
// run finishes. Component-scoped, so leaving the step ends it.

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
import type { EvidenceRevision, RunStateDto } from '@evidgate/sdk';

import { RunsDataService } from '../../../core/data/runs-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import type { AttemptRow } from '../../../shared/run/attempt-summary';
import { toAttemptRow } from '../../../shared/run/attempt-summary';
import { toDecisionCandidate } from '../../../shared/run/decision-mapper';
import { readDecisionBody } from '../../../shared/run/decision-reader';
import { refusesAccess } from '../../../shared/run/decision-refusal';
import type { DecisionViewModel } from '../../../shared/run/decision-view-model';
import { PollCadence } from '../../../shared/time/poll-cadence';
import {
  sampleRunSelection,
  selectSampleRun,
  type SampleRunSelection,
} from '../data/sample-run-selection';

/** The first page is all this step shows; the run page has the rest. */
export const SAMPLE_ATTEMPTS_LIMIT = 20;

type RunLifecycle = RunStateDto['state'];

/** A canceled run is dropped rather than held, so the step keeps looking after one. */
const FINISHED: Partial<Record<RunLifecycle, true>> = {
  complete: true,
  incomplete: true,
};

interface SampleRunState {
  readonly projectId: string | null;
  readonly phase: 'loading' | 'ready' | 'failed';
  /** A first read that failed, or a refusal that withdrew what was shown. */
  readonly loadError: ApiError | null;
  /** The run this step follows; `null` until one that was not canceled is found. */
  readonly run: RunStateDto | null;
  /** There is no run to follow because the ones seen were canceled. */
  readonly canceled: boolean;
  /** A later read that failed; the last answer stays on screen. */
  readonly pollError: ApiError | null;
  /** The page no longer checks by itself. */
  readonly stopped: boolean;
  /** The last served `Retry-After`; meaningful only while `waiting` is true. */
  readonly retryAfterSeconds: number | null;
  /** The check the visitor asked for: under way, answered, or none worth reporting. */
  readonly check: 'none' | 'busy' | 'done';
  readonly attempts: AttemptRow[] | null;
  readonly attemptsStatus: 'loading' | 'ready' | 'error';
  readonly attemptsError: ApiError | null;
  readonly moreAttempts: boolean;
  readonly decision: DecisionViewModel | null;
  readonly decisionUpdating: boolean;
  readonly decisionError: ApiError | null;
  readonly shadowIgnored: boolean;
  /** The newest frozen evidence revision of a finished run, when the server has one. */
  readonly revision: EvidenceRevision | null;
}

const NO_RESULTS = {
  attempts: null,
  attemptsStatus: 'loading',
  attemptsError: null,
  moreAttempts: false,
  decision: null,
  decisionUpdating: false,
  decisionError: null,
  shadowIgnored: false,
  revision: null,
} as const;

const EMPTY_STATE: SampleRunState = {
  projectId: null,
  phase: 'loading',
  loadError: null,
  run: null,
  canceled: false,
  pollError: null,
  stopped: false,
  retryAfterSeconds: null,
  check: 'none',
  ...NO_RESULTS,
};

export function isTerminalRun(run: RunStateDto | null): boolean {
  return run !== null && FINISHED[run.state] === true;
}

/** A run that has not started has no attempts or decision to read. */
export function hasRunResults(run: RunStateDto | null): boolean {
  return run !== null && run.state !== 'created' && run.state !== 'queued';
}

export function isTransient(error: ApiError): boolean {
  return (
    error.retryable ||
    error.kind === 'rate_limited' ||
    error.kind === 'unavailable' ||
    error.kind === 'network' ||
    error.kind === 'timeout'
  );
}

export function apiErrorOf(cause: unknown): ApiError {
  if (!isApiRequestError(cause)) throw cause;
  return cause.error;
}

export const SampleRunStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(RunsDataService),
    doc: inject(DOCUMENT),
    wait: createRetryAfterWait(),
    io: { epoch: 0, reading: false, queued: false, forceResults: false },
  })),
  withComputed((store) => ({
    waiting: computed(() => !store.wait.ready()),
    terminal: computed(() => isTerminalRun(store.run())),
    hasResults: computed(() => hasRunResults(store.run())),
  })),
  withMethods((store) => {
    const cadence = new PollCadence(store.doc, {
      poll: () => void poll(),
      // A queued read the hidden tab held back is still owed, even for a finished run.
      wanted: () =>
        store.projectId() !== null &&
        store.phase() !== 'failed' &&
        (store.io.queued || (!store.stopped() && !store.terminal())),
    });

    /** Holds the server's `Retry-After`; returns the least wait before the next read. */
    function heed(error: ApiError): number {
      if (error.kind === 'rate_limited' || error.kind === 'unavailable') {
        store.wait.start(error.retryAfterSeconds);
        patchState(store, { retryAfterSeconds: error.retryAfterSeconds });
      }
      return (error.retryAfterSeconds ?? 0) * 1000;
    }

    function scheduleNext(minimumMs: number): void {
      if (!cadence.scheduleNext(minimumMs)) patchState(store, { stopped: true });
    }

    async function readRun(projectId: string, epoch: number): Promise<SampleRunSelection> {
      const known = store.run();
      if (known !== null) return sampleRunSelection(await store.data.get(known.run_id));
      return selectSampleRun({
        list: (query) => store.data.list(projectId, query),
        get: (runId) => store.data.get(runId),
        abandoned: () => epoch !== store.io.epoch,
      });
    }

    /** A late answer about a project or a run that is no longer the one shown. */
    function superseded(runId: string, epoch: number): boolean {
      return epoch !== store.io.epoch || store.run()?.run_id !== runId;
    }

    async function readAttempts(runId: string, epoch: number): Promise<number> {
      try {
        const page = await store.data.listAttempts(runId, { limit: SAMPLE_ATTEMPTS_LIMIT });
        if (superseded(runId, epoch)) return 0;
        patchState(store, {
          attempts: page.items.map(toAttemptRow),
          attemptsStatus: 'ready',
          attemptsError: null,
          moreAttempts: page.next_cursor !== null,
        });
        return 0;
      } catch (cause) {
        if (superseded(runId, epoch)) return 0;
        const error = apiErrorOf(cause);
        const kept = refusesAccess(error) ? null : store.attempts();
        patchState(store, {
          attempts: kept,
          attemptsStatus: kept === null ? 'error' : 'ready',
          attemptsError: error,
        });
        return heed(error);
      }
    }

    async function readDecision(runId: string, epoch: number): Promise<number> {
      patchState(store, { decisionUpdating: true });
      try {
        const body = await store.data.getDecision(runId);
        if (superseded(runId, epoch)) return 0;
        const candidate = toDecisionCandidate(readDecisionBody(body));
        patchState(store, {
          decision: candidate.kind === 'shadow' ? store.decision() : candidate,
          shadowIgnored: candidate.kind === 'shadow',
          decisionUpdating: false,
          decisionError: null,
        });
        return 0;
      } catch (cause) {
        if (superseded(runId, epoch)) return 0;
        const error = apiErrorOf(cause);
        patchState(store, {
          decision: refusesAccess(error) ? null : store.decision(),
          decisionUpdating: false,
          decisionError: error,
        });
        return heed(error);
      }
    }

    async function readRevision(runId: string, epoch: number): Promise<void> {
      try {
        const page = await store.data.listEvidenceRevisions(runId, { limit: 1 });
        if (superseded(runId, epoch)) return;
        patchState(store, { revision: page.items[0] ?? null });
      } catch (cause) {
        if (superseded(runId, epoch)) return;
        const error = apiErrorOf(cause);
        heed(error);
        // A finished run is not polled, so say so and offer the check that reads this again.
        patchState(store, {
          revision: refusesAccess(error) ? null : store.revision(),
          pollError: error,
          stopped: true,
        });
      }
    }

    /** Returns the least wait the refusals ask for before the next read. */
    async function readResults(run: RunStateDto, epoch: number, reread: boolean): Promise<number> {
      const frozen = isTerminalRun(run) && run.current_evidence_revision_id !== null;
      const [attemptsWait, decisionWait] = await Promise.all([
        readAttempts(run.run_id, epoch),
        reread ? readDecision(run.run_id, epoch) : 0,
        reread && frozen ? readRevision(run.run_id, epoch) : undefined,
      ]);
      return Math.max(attemptsWait, decisionWait);
    }

    function fail(error: ApiError): void {
      if (refusesAccess(error)) {
        cadence.cancel();
        patchState(store, {
          ...EMPTY_STATE,
          projectId: store.projectId(),
          phase: 'failed',
          loadError: error,
        });
        return;
      }
      const minimumMs = heed(error);
      if (store.phase() !== 'ready') {
        patchState(store, { phase: 'failed', loadError: error });
        return;
      }
      patchState(store, { pollError: error });
      // A finished run is never read on a timer; the check the visitor asks for reads it again.
      if (isTransient(error) && !store.terminal()) scheduleNext(minimumMs);
      else patchState(store, { stopped: true });
    }

    async function poll(): Promise<void> {
      const projectId = store.projectId();
      if (projectId === null || store.io.reading) return;
      if (store.doc.hidden) {
        cadence.pause();
        return;
      }
      const epoch = store.io.epoch;
      store.io.reading = true;
      store.io.queued = false;
      cadence.cancel();
      try {
        const { run, canceled } = await readRun(projectId, epoch);
        if (epoch !== store.io.epoch) return;
        const before = store.run();
        const changed =
          before?.state !== run?.state ||
          before?.current_evidence_revision_id !== run?.current_evidence_revision_id;
        const forced = store.io.forceResults;
        store.io.forceResults = false;
        patchState(store, {
          phase: 'ready',
          loadError: null,
          pollError: null,
          run,
          canceled,
          ...(run === null ? NO_RESULTS : {}),
          ...(changed && store.check() === 'done' ? { check: 'none' } : {}),
        });
        let minimumMs = 0;
        if (run !== null && hasRunResults(run)) {
          minimumMs = await readResults(run, epoch, changed || forced);
          if (epoch !== store.io.epoch) return;
        }
        if (!isTerminalRun(run)) scheduleNext(minimumMs);
      } catch (cause) {
        if (epoch !== store.io.epoch) return;
        fail(apiErrorOf(cause));
      } finally {
        if (epoch === store.io.epoch) finishRead();
      }
    }

    function startRequested(): void {
      store.io.forceResults = true;
      patchState(store, { stopped: false });
      void poll();
    }

    /** Reads the run and its results now, or once the read under way has ended. */
    function readAgain(): void {
      if (store.io.reading) store.io.queued = true;
      else startRequested();
    }

    /** Runs the read asked for meanwhile, or reports that the requested check is answered. */
    function finishRead(): void {
      store.io.reading = false;
      if (store.io.queued && store.wait.ready() && store.phase() !== 'failed') {
        startRequested();
        return;
      }
      const skipped = store.io.queued;
      store.io.queued = false;
      if (store.check() !== 'busy') return;
      // A check that did not run, or whose reads failed, has nothing to report.
      const answered = !skipped && store.pollError() === null && store.decisionError() === null;
      patchState(store, { check: answered ? 'done' : 'none' });
    }

    function reset(): void {
      store.io.epoch += 1;
      store.io.reading = false;
      store.io.queued = false;
      store.io.forceResults = false;
      cadence.cancel();
      store.wait.clear();
    }

    return {
      start(projectId: string): void {
        if (store.projectId() === projectId) return;
        reset();
        patchState(store, { ...EMPTY_STATE, projectId });
        cadence.restartWindow();
        cadence.listen();
        void poll();
      },
      /** Reads again with a full window ahead; ignored while the server asked to wait. */
      checkNow(): void {
        if (!store.wait.ready() || store.check() === 'busy') return;
        cadence.restartWindow();
        patchState(store, {
          check: 'busy',
          ...(store.phase() === 'failed' ? { phase: 'loading', loadError: null } : {}),
        });
        readAgain();
      },
      /** Re-reads the attempts and the decision of a run that may no longer be polled. */
      retryResults(): void {
        if (store.run() !== null && store.wait.ready()) readAgain();
      },
      dispose(): void {
        reset();
        cadence.unlisten();
      },
    };
  }),
  withHooks({
    onDestroy: (store) => store.dispose(),
  }),
);
