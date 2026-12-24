// The comparison step's reads: the sample run, its reports (newest first) and the selected report's
// comparison. Reading a comparison completes nothing; the run's evidence revision does that.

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
import type { RunReportPage, RunStateDto } from '@evidgate/sdk';

import { ReportComparisonDataService } from '../../../core/data/report-comparison-data.service';
import { RunsDataService } from '../../../core/data/runs-data.service';
import type { ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { retainKeysetRows, RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { takeKeysetPage } from '../../../shared/keyset-walk';
import { refusesAccess } from '../../../shared/run/decision-refusal';
import { PollCadence } from '../../../shared/time/poll-cadence';
import { sampleRunSelection, selectSampleRun } from '../data/sample-run-selection';
import { apiErrorOf, isTransient } from '../sample-run/sample-run.store';
import {
  CASE_PAGE_SIZE,
  EMPTY_STATE,
  isSettledRun,
  NO_REPORTS,
  PAGE_REFUSALS,
  REPORT_PAGE_SIZE,
  type ComparisonState,
} from './report-compare.state';

export const ReportCompareStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    data: inject(ReportComparisonDataService),
    runs: inject(RunsDataService),
    doc: inject(DOCUMENT),
    cap: inject(RETAINED_ROWS_CAP),
    wait: createRetryAfterWait(),
    io: {
      epoch: 0,
      comparison: 0,
      reading: false,
      queued: false,
      seenReports: new Set<string>(),
      seenCases: new Set<string>(),
    },
  })),
  withComputed((store) => ({
    waiting: computed(() => !store.wait.ready()),
    settled: computed(() => isSettledRun(store.run())),
    selectedId: computed(() => store.chosenId() ?? store.reports()[0]?.report_id ?? null),
  })),
  withComputed((store) => ({
    selected: computed(
      () => store.reports().find((report) => report.report_id === store.selectedId()) ?? null,
    ),
  })),
  withMethods((store) => {
    const cadence = new PollCadence(store.doc, {
      poll: () => void poll(),
      wanted: () =>
        store.projectId() !== null &&
        store.phase() !== 'failed' &&
        (store.io.queued || !store.stopped()),
    });

    /** Holds the server's `Retry-After`; returns the least wait before the next read. */
    function heed(error: ApiError): number {
      if (error.kind === 'rate_limited' || error.kind === 'unavailable') {
        store.wait.start(error.retryAfterSeconds);
      }
      return (error.retryAfterSeconds ?? 0) * 1000;
    }

    async function readRun(projectId: string, epoch: number): Promise<RunStateDto | null> {
      const known = store.run();
      if (known !== null) return sampleRunSelection(await store.runs.get(known.run_id)).run;
      const selection = await selectSampleRun({
        list: (query) => store.runs.list(projectId, query),
        get: (runId) => store.runs.get(runId),
        abandoned: () => epoch !== store.io.epoch,
      });
      return selection.run;
    }

    function dropComparisonReads(): void {
      store.io.comparison += 1;
      store.io.seenReports = new Set();
      store.io.seenCases = new Set();
    }

    /** Newer reports go in front; more new ones than one page holds restart the list. */
    function mergeReports(page: RunReportPage): void {
      const current = store.reports();
      const fresh = page.items.filter((report) => !store.io.seenReports.has(report.report_id));
      const restart =
        current.length === 0 || (fresh.length === page.items.length && page.next_cursor !== null);
      if (!restart && fresh.length === 0) return;
      if (restart) store.io.seenReports = new Set();
      for (const report of fresh) store.io.seenReports.add(report.report_id);
      const kept = retainKeysetRows(
        restart ? fresh : [...fresh, ...current],
        restart ? page.next_cursor : store.reportsCursor(),
        store.cap,
      );
      const chosen = store.chosenId();
      patchState(store, {
        reports: kept.rows,
        reportsCursor: kept.nextCursor,
        reportsCapped: kept.capped,
        chosenId: kept.rows.some((report) => report.report_id === chosen) ? chosen : null,
        olderLoaded: false,
      });
    }

    function patchComparison(patch: Partial<ComparisonState>): void {
      const current = store.comparison();
      if (current !== null) patchState(store, { comparison: { ...current, ...patch } });
    }

    /** Reads one report's first page; returns the least wait a refusal asks for. */
    async function readComparison(reportId: string): Promise<number> {
      const run = store.run();
      if (run === null) return 0;
      const ticket = ++store.io.comparison;
      patchState(store, {
        comparison: {
          reportId,
          status: 'loading',
          body: null,
          cases: [],
          nextCursor: null,
          capped: false,
          loadingMore: false,
          error: null,
        },
      });
      try {
        const body = await store.data.getComparison(run.run_id, reportId, {
          limit: CASE_PAGE_SIZE,
        });
        if (ticket !== store.io.comparison) return 0;
        const step = takeKeysetPage({
          cursor: null,
          items: body.cases,
          nextCursor: body.next_cursor,
          seen: new Set<string>(),
          keyOf: (row) => row.case_ref,
          refusals: PAGE_REFUSALS,
        });
        if (step.outcome === 'refused') {
          patchComparison({ status: 'error', error: step.error });
          return 0;
        }
        store.io.seenCases = step.seen;
        const kept = retainKeysetRows(step.fresh, step.nextCursor, store.cap);
        patchComparison({
          status: 'ready',
          body,
          cases: kept.rows,
          nextCursor: kept.nextCursor,
          capped: kept.capped,
        });
        return 0;
      } catch (cause) {
        if (ticket !== store.io.comparison) return 0;
        const error = apiErrorOf(cause);
        patchComparison({ status: 'error', error });
        return heed(error);
      }
    }

    /** A new action of the visitor's replaces what the last one, or the last check, reported. */
    function acted(): void {
      const check = store.check() === 'done' ? 'none' : store.check();
      patchState(store, { olderLoaded: false, check });
    }

    async function loadMoreCases(): Promise<void> {
      const run = store.run();
      const current = store.comparison();
      const cursor = current?.nextCursor ?? null;
      if (run === null || current === null || cursor === null) return;
      if (current.loadingMore || !store.wait.ready()) return;
      const ticket = store.io.comparison;
      acted();
      patchComparison({ loadingMore: true, error: null });
      try {
        const body = await store.data.getComparison(run.run_id, current.reportId, {
          limit: CASE_PAGE_SIZE,
          cursor,
        });
        if (ticket !== store.io.comparison) return;
        const step = takeKeysetPage({
          cursor,
          items: body.cases,
          nextCursor: body.next_cursor,
          seen: store.io.seenCases,
          keyOf: (row) => row.case_ref,
          refusals: PAGE_REFUSALS,
        });
        if (step.outcome === 'refused') {
          patchComparison({ loadingMore: false, nextCursor: null, error: step.error });
          return;
        }
        store.io.seenCases = step.seen;
        const kept = retainKeysetRows(
          [...current.cases, ...step.fresh],
          step.nextCursor,
          store.cap,
        );
        patchComparison({
          loadingMore: false,
          cases: kept.rows,
          nextCursor: kept.nextCursor,
          capped: kept.capped,
        });
      } catch (cause) {
        if (ticket !== store.io.comparison) return;
        const error = apiErrorOf(cause);
        heed(error);
        patchComparison({ loadingMore: false, error });
      }
    }

    async function loadMoreReports(): Promise<void> {
      const run = store.run();
      const cursor = store.reportsCursor();
      if (run === null || cursor === null) return;
      if (store.loadingReports() || !store.wait.ready()) return;
      const epoch = store.io.epoch;
      const stale = () => epoch !== store.io.epoch || store.run()?.run_id !== run.run_id;
      acted();
      patchState(store, { loadingReports: true, reportsError: null });
      try {
        const page = await store.data.listReports(run.run_id, { limit: REPORT_PAGE_SIZE, cursor });
        if (stale()) return;
        const step = takeKeysetPage({
          cursor,
          items: page.items,
          nextCursor: page.next_cursor,
          seen: store.io.seenReports,
          keyOf: (row) => row.report_id,
          refusals: PAGE_REFUSALS,
        });
        if (step.outcome === 'refused') {
          patchState(store, {
            loadingReports: false,
            reportsCursor: null,
            reportsError: step.error,
          });
          return;
        }
        store.io.seenReports = step.seen;
        const kept = retainKeysetRows(
          [...store.reports(), ...step.fresh],
          step.nextCursor,
          store.cap,
        );
        patchState(store, {
          loadingReports: false,
          reports: kept.rows,
          reportsCursor: kept.nextCursor,
          reportsCapped: kept.capped,
          olderLoaded: true,
        });
      } catch (cause) {
        if (stale()) return;
        const error = apiErrorOf(cause);
        heed(error);
        patchState(store, { loadingReports: false, reportsError: error });
      }
    }

    function fail(error: ApiError): void {
      if (refusesAccess(error)) {
        cadence.cancel();
        dropComparisonReads();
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
      if (!isTransient(error) || !cadence.scheduleNext(minimumMs)) {
        patchState(store, { stopped: true });
      }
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
        const run = await readRun(projectId, epoch);
        if (epoch !== store.io.epoch) return;
        if (run?.run_id !== store.run()?.run_id) {
          dropComparisonReads();
          patchState(store, NO_REPORTS);
        }
        if (run !== null) {
          const page = await store.data.listReports(run.run_id, { limit: REPORT_PAGE_SIZE });
          if (epoch !== store.io.epoch) return;
          mergeReports(page);
        }
        // Published with its reports: a run that settled must not outlive a failed read of them.
        patchState(store, { run, phase: 'ready', loadError: null, pollError: null });
        const selected = store.selectedId();
        const minimumMs =
          selected !== null && store.comparison()?.reportId !== selected
            ? await readComparison(selected)
            : 0;
        if (epoch !== store.io.epoch) return;
        if (!cadence.scheduleNext(minimumMs)) {
          patchState(store, { stopped: true });
        }
      } catch (cause) {
        if (epoch !== store.io.epoch) return;
        fail(apiErrorOf(cause));
      } finally {
        if (epoch === store.io.epoch) finishRead();
      }
    }

    function startRequested(): void {
      patchState(store, { stopped: false });
      void poll();
    }

    function finishRead(): void {
      store.io.reading = false;
      if (store.io.queued && store.wait.ready() && store.phase() !== 'failed') {
        startRequested();
        return;
      }
      const skipped = store.io.queued;
      store.io.queued = false;
      if (store.check() !== 'busy') return;
      const answered = !skipped && store.pollError() === null && store.phase() === 'ready';
      patchState(store, { check: answered ? 'done' : 'none' });
    }

    function reset(): void {
      store.io.epoch += 1;
      store.io.reading = false;
      store.io.queued = false;
      cadence.cancel();
      store.wait.clear();
      dropComparisonReads();
    }

    return {
      /** Restarts only for another project; `run` is the sample run the wizard already knows. */
      start(projectId: string, run: RunStateDto | null): void {
        if (store.projectId() === projectId) return;
        reset();
        patchState(store, { ...EMPTY_STATE, projectId, run });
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
        if (store.io.reading) store.io.queued = true;
        else startRequested();
      },
      select(reportId: string): void {
        const current = store.comparison();
        acted();
        patchState(store, { chosenId: reportId });
        if (current?.reportId === reportId && current.status !== 'error') return;
        void readComparison(reportId);
      },
      retryComparison(): void {
        const reportId = store.selectedId();
        if (reportId !== null && store.wait.ready()) void readComparison(reportId);
      },
      loadMoreCases,
      loadMoreReports,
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
