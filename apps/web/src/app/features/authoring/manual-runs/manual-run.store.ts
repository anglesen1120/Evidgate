// One manual run being executed: header, the 50-row rail window over a case array indexed by
// position, background paging (50 then 200 per page), drafts kept in memory and the single record
// intent (one key per press, same key and body on retry, never shown saved before 2xx).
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
import type { ManualRunCaseDto, ManualRunCloseDto, ManualRunDetailDto } from '@evidgate/sdk';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunFilesStore } from './manual-run-files.store';
import { createReadActions } from './manual-run-reads';
import { createRecordActions } from './manual-run-records';
import {
  FIRST_PAGE_LIMIT,
  MANUAL_RUN_WRITE,
  RAIL_WINDOW,
  caseViewOf,
  countsWithWithoutResult,
  EMPTY_COUNTS,
  headerOf,
  isAccessLost,
  isRunClosed,
  isUnknownOutcome,
  type BindOutcome,
  type CloseBlock,
  type DraftEntry,
  type Intent,
  type ManualRunAnnouncement,
  type ManualRunCaseView,
  type RailRow,
  type RecordBlock,
  type RefCheck,
  type ResultStatus,
  type RunHeader,
  type UnsentItem,
} from './manual-run.model';
import {
  createRunIo,
  draftHasWork,
  EMPTY_RUN_STATE,
  firstOpenPosition,
  localError,
  railPageOf,
  railRowsOf,
  recordBlockOf,
  type RunDraft,
  type RunState,
} from './manual-run-run.model';

export type ReadOnlyReason = 'role' | 'lost' | 'closed';

export const ManualRunStore = signalStore(
  withState<RunState>(EMPTY_RUN_STATE),
  withProps(() => ({
    data: inject(ManualRunsDataService),
    releases: inject(ReleasesDataService),
    files: inject(ManualRunFilesStore),
    session: inject(SessionStore),
    io: createRunIo(),
  })),
  withComputed((store) => {
    const readOnlyReason = computed<ReadOnlyReason | null>(() => {
      if (store.header()?.state === 'closed') return 'closed';
      if (store.lost()) return 'lost';
      if (!store.session.has(MANUAL_RUN_WRITE)) return 'role';
      return null;
    });
    const counts = computed(() => store.header()?.counts ?? EMPTY_COUNTS);
    const total = computed(() => store.header()?.caseCount ?? 0);
    const activeCase = computed<ManualRunCaseView | null>(
      () => store.cases()[store.activePosition()] ?? null,
    );
    const release = computed<RefCheck>(() => store.releaseCheck());
    const drafts = computed<ReadonlyMap<string, DraftEntry>>(() => {
      const map = new Map<string, DraftEntry>();
      const byCase = store.files.byCase();
      const states = store.draftStates();
      const ids = new Set([...Object.keys(states), ...Object.keys(byCase)]);
      for (const id of ids) {
        const draft = states[id];
        const files = byCase[id] ?? [];
        if (!draftHasWork(draft, files.length)) continue;
        map.set(id, { note: draft?.note ?? '', files, intent: draft?.intent ?? null });
      }
      return map;
    });
    const activeDraft = computed<DraftEntry | null>(() => {
      const view = activeCase();
      if (view === null) return null;
      const draft = store.draftStates()[view.runCaseId];
      return {
        note: draft?.note ?? '',
        files: store.files.files(view.runCaseId),
        intent: draft?.intent ?? null,
      };
    });
    const unsent = computed<readonly UnsentItem[]>(() => {
      const reason = readOnlyReason();
      if (reason !== 'closed' && reason !== 'lost') return [];
      const states = store.draftStates();
      const byCase = store.files.byCase();
      const items: UnsentItem[] = [];
      const views = Object.values(store.cases()).sort((a, b) => a.position - b.position);
      for (const view of views) {
        const draft = states[view.runCaseId];
        const files = byCase[view.runCaseId] ?? [];
        if (!draftHasWork(draft, files.length)) continue;
        items.push({
          runCaseId: view.runCaseId,
          position: view.position,
          title: view.case.title,
          status: draft?.intent?.status ?? null,
          note: draft?.note ?? '',
          fileNames: files.map((file) => file.name),
        });
      }
      return items;
    });
    const unsentCount = computed(() => unsent().length);
    const railRows = computed<readonly RailRow[]>(() =>
      railRowsOf(store.railPage(), total(), store.cases(), store.draftStates()),
    );
    const closeBlocked = computed<CloseBlock | null>(() => {
      let sending = 0;
      let unconfirmed = 0;
      for (const draft of Object.values(store.draftStates())) {
        if (draft.intent?.state === 'sending') sending += 1;
        else if (draft.intent?.state === 'unknown') unconfirmed += 1;
      }
      if (sending > 0) return { kind: 'sending', count: sending };
      if (unconfirmed > 0) return { kind: 'unconfirmed', count: unconfirmed };
      return null;
    });
    const recordBlocked = computed<RecordBlock | null>(() => {
      const view = activeCase();
      if (view === null || store.header()?.state === 'closed') return null;
      const draft = store.draftStates()[view.runCaseId];
      return recordBlockOf(draft?.note ?? '', draft?.intent, store.files.blocking(view.runCaseId));
    });
    const dirty = computed(() => {
      const states = store.draftStates();
      const byCase = store.files.byCase();
      const ids = new Set([...Object.keys(states), ...Object.keys(byCase)]);
      for (const id of ids) {
        if (draftHasWork(states[id], (byCase[id] ?? []).length)) return true;
      }
      return false;
    });
    return {
      readOnlyReason,
      counts,
      total,
      activeCase,
      release,
      drafts,
      activeDraft,
      unsent,
      unsentCount,
      railRows,
      closeBlocked,
      recordBlocked,
      canWrite: computed(() => readOnlyReason() === null),
      dirty,
    };
  }),
  withMethods((store) => {
    function say(announcement: ManualRunAnnouncement): void {
      patchState(store, { announcement });
    }

    function abortAll(): void {
      store.io.loadAbort?.abort();
      store.io.walkAbort?.abort();
      store.io.refreshAbort?.abort();
      store.io.headerAbort?.abort();
      store.io.releaseAbort?.abort();
      store.io.recordAbort?.abort();
      store.io.bindAbort?.abort();
      store.io.recordAbort = null;
      store.files.abortAll();
    }

    function mergePage(entryIndex: number, rows: readonly ManualRunCaseDto[]): void {
      const cases: Record<number, ManualRunCaseView> = { ...store.cases() };
      for (const row of rows) {
        cases[row.position] = caseViewOf(row);
        store.io.casePage.set(row.position, entryIndex);
      }
      patchState(store, { cases });
    }

    function headersOf(dto: ManualRunDetailDto): RunHeader {
      return headerOf(dto);
    }

    function markClosedByOther(): void {
      const header = store.header();
      // This session's own close already made the header closed: a later 409 is its echo.
      if (header?.state === 'closed' && !store.closedByOther()) return;
      patchState(store, {
        closedByOther: true,
        announcement: { kind: 'run-closed' },
        ...(header === null ? {} : { header: { ...header, state: 'closed' } }),
      });
      void reads.rereadHeader();
    }

    function setDraft(runCaseId: string, draft: RunDraft | null): void {
      const next: Record<string, RunDraft> = { ...store.draftStates() };
      if (draft === null || (draft.note === '' && draft.intent === null)) delete next[runCaseId];
      else next[runCaseId] = draft;
      patchState(store, { draftStates: next });
    }

    function setIntent(runCaseId: string, intent: Intent | null): void {
      const current = store.draftStates()[runCaseId] ?? { note: '', intent: null };
      setDraft(runCaseId, { note: current.note, intent });
    }

    function announceCaseChange(): void {
      const view = store.cases()[store.activePosition()];
      if (view === undefined) return;
      say({
        kind: 'case',
        position: view.position,
        total: store.total(),
        title: view.case.title,
        status: view.latestResult?.status ?? null,
      });
    }

    function filesHandlers() {
      return {
        onClosed: () => markClosedByOther(),
        onAccessLost: () => patchState(store, { lost: true }),
        onSettled: (item: { readonly name: string; readonly phase: string }) => {
          const state =
            item.phase === 'ready' ? 'ready' : item.phase === 'refused' ? 'refused' : 'failed';
          say({ kind: 'file', name: item.name, state });
        },
        onDownloadStarted: () => say({ kind: 'download-started' }),
      };
    }

    const reads = createReadActions({
      data: store.data,
      releases: store.releases,
      io: store.io,
      runId: () => store.runId(),
      header: () => store.header(),
      activePosition: () => store.activePosition(),
      total: () => store.total(),
      cases: () => store.cases(),
      pagesError: () => store.pagesError(),
      patch: (partial) => patchState(store, partial),
      say,
      mergePage,
      markClosedByOther,
    });
    const records = createRecordActions({
      data: store.data,
      files: store.files,
      io: store.io,
      runId: () => store.runId(),
      header: () => store.header(),
      counts: () => store.counts(),
      activeCase: () => store.activeCase(),
      readOnly: () => store.readOnlyReason() !== null,
      cases: () => store.cases(),
      draftStates: () => store.draftStates(),
      patch: (partial) => patchState(store, partial),
      say,
      setDraft,
      setIntent,
      markClosedByOther,
      refreshCurrentPage: () => reads.refreshCurrentPage(),
    });

    return {
      /** Opens a run at `position` (or the first case without a result, else 1). */
      async open(runId: string, position: number | null): Promise<void> {
        abortAll();
        const loadSeq = ++store.io.loadSeq;
        store.io.frozen.clear();
        store.io.nextCursor = null;
        store.io.pages = [];
        store.io.casePage.clear();
        store.io.waitingForAll = false;
        store.io.bindIntent.settle(null);
        store.files.bind(runId, filesHandlers());
        patchState(store, { ...EMPTY_RUN_STATE, runId, status: 'loading' });
        const abort = new AbortController();
        store.io.loadAbort = abort;
        const { signal } = abort;
        try {
          const dto = await store.data.get(runId, { limit: FIRST_PAGE_LIMIT }, signal);
          if (signal.aborted || store.io.loadSeq !== loadSeq) return;
          const header = headersOf(dto);
          const cases: Record<number, ManualRunCaseView> = {};
          for (const row of dto.cases) {
            cases[row.position] = caseViewOf(row);
            store.io.casePage.set(row.position, 0);
          }
          store.io.pages = [{ cursor: null, limit: FIRST_PAGE_LIMIT }];
          store.io.nextCursor = dto.next_cursor;
          const chosen =
            position !== null && position >= 1
              ? position
              : firstOpenPosition(header.caseCount, cases);
          patchState(store, {
            header,
            cases,
            status: 'ready',
            loadError: null,
            activePosition: chosen,
            railPage: railPageOf(chosen),
            allLoaded: dto.next_cursor === null,
          });
          if (dto.next_cursor !== null) void reads.walk();
          if (header.releaseId !== null) void reads.readRelease(runId, header.releaseId);
        } catch (error) {
          if (signal.aborted || store.io.loadSeq !== loadSeq) return;
          if (!isApiRequestError(error)) throw error;
          patchState(store, { status: 'error', loadError: error.error });
        }
      },

      select(position: number): void {
        const total = store.total();
        const clamped = Math.min(Math.max(1, position), Math.max(1, total));
        patchState(store, { activePosition: clamped, railPage: railPageOf(clamped) });
        announceCaseChange();
      },

      setRailPage(page: number): void {
        const pages = Math.max(1, Math.ceil(store.total() / RAIL_WINDOW));
        patchState(store, { railPage: Math.min(Math.max(1, page), pages) });
      },

      previous(): void {
        const target = store.activePosition() - 1;
        if (target >= 1) this.select(target);
      },

      next(): void {
        const target = store.activePosition() + 1;
        if (target <= store.total()) this.select(target);
      },

      nextWithoutResult(): void {
        const total = store.total();
        const cases = store.cases();
        const states = store.draftStates();
        for (let position = store.activePosition() + 1; position <= total; position += 1) {
          const view = cases[position];
          if (view === undefined || view.latestResult !== null) continue;
          const intent = states[view.runCaseId]?.intent;
          if (intent?.state === 'sending' || intent?.state === 'unknown') continue;
          this.select(position);
          return;
        }
        if (!store.allLoaded()) {
          store.io.waitingForAll = true;
          say({ kind: 'still-loading' });
        }
      },

      /** Keeps the note in memory; ignored while an intent is sending or unknown, and read-only lost. */
      setNote: (text: string) => records.setNote(text),

      /** One press = one intent: a frozen key and body; nothing shown saved before a 2xx. */
      record: (status: ResultStatus) => records.record(status),

      /** Retries the unknown outcome with the same key and body. */
      retry: () => records.retry(),

      /** Shows the server's latest for the unresolved case, then drops the unknown intent. */
      reread: () => records.reread(),

      /** Re-fetches only the page that holds the active case, with the cursor that produced it. */
      refreshCase: () => records.refreshCase(),

      /** Resumes the background page walk after a failed page. */
      retryPages(): void {
        if (store.pagesError() === null) return;
        patchState(store, { pagesError: null });
        void reads.walk();
      },

      /** Binds a release to the open run; key kept for an identical retry of the same id. */
      async bind(releaseId: string): Promise<BindOutcome> {
        const runId = store.runId();
        const header = store.header();
        if (runId === null || header === null) {
          return { kind: 'refused', error: localError('run_not_open') };
        }
        const id = releaseId.trim();
        if (id === '') return { kind: 'refused', error: localError('release_id_required') };
        store.io.bindAbort?.abort();
        const abort = new AbortController();
        store.io.bindAbort = abort;
        const { signal } = abort;
        const key = store.io.bindIntent.keyFor({ runId, releaseId: id });
        try {
          const answer = await store.data.bind(runId, id, key, signal);
          if (signal.aborted || store.runId() !== runId) return { kind: 'aborted' };
          store.io.bindIntent.settle(null);
          const current = store.header();
          if (current !== null) {
            patchState(store, {
              header: { ...current, releaseId: answer.release_id },
              announcement: { kind: 'bound' },
            });
          }
          void reads.readRelease(runId, answer.release_id);
          return { kind: 'bound', releaseId: answer.release_id };
        } catch (error) {
          if (signal.aborted || store.runId() !== runId) return { kind: 'aborted' };
          if (!isApiRequestError(error)) throw error;
          const failure = error.error;
          if (isRunClosed(failure)) {
            store.io.bindIntent.settle(failure);
            markClosedByOther();
            return { kind: 'closed' };
          }
          if (isAccessLost(failure) && failure.kind !== 'not_found') {
            store.io.bindIntent.settle(failure);
            patchState(store, { lost: true });
            return { kind: 'refused', error: failure };
          }
          if (isUnknownOutcome(failure)) return { kind: 'unknown', error: failure };
          store.io.bindIntent.settle(failure);
          return { kind: 'refused', error: failure };
        }
      },

      /** A close receipt from this page's close dialog: closed now, header re-read for closed_at. */
      onClosed(receipt: ManualRunCloseDto): void {
        const header = store.header();
        if (header === null) return;
        patchState(store, {
          header: {
            ...header,
            state: 'closed',
            counts: countsWithWithoutResult(header.counts, receipt.without_result_count),
            releaseId: receipt.release_id ?? header.releaseId,
            manualEvidenceRevisionId: receipt.manual_evidence_revision_id,
            contentHash: receipt.content_hash,
          },
          closedByOther: false,
          announcement: { kind: 'closed' },
        });
        void reads.rereadHeader();
      },

      /** Achieves a lost session: drafts stay on screen in memory; nothing is sent any more. */
      sessionLost(): void {
        patchState(store, { lost: true });
        store.io.recordAbort?.abort();
        store.io.walkAbort?.abort();
      },
    };
  }),
  withHooks((store) => {
    let unregister: (() => void) | undefined;
    return {
      onInit: () => {
        unregister = store.session.onSessionEnd(() => store.sessionLost());
      },
      onDestroy: () => {
        unregister?.();
        store.io.loadAbort?.abort();
        store.io.walkAbort?.abort();
        store.io.refreshAbort?.abort();
        store.io.headerAbort?.abort();
        store.io.releaseAbort?.abort();
        store.io.recordAbort?.abort();
        store.io.bindAbort?.abort();
        store.files.abortAll();
        store.files.bind(null, null);
      },
    };
  }),
);
