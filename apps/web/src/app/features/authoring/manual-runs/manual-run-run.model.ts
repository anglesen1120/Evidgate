// State and pure helpers of the run page store: the case window array keyed by position, the
// drafts kept in memory, the frozen record intent and the background page walk bookkeeping.
import type { RecordManualResultRequest } from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import {
  NOTE_MAX,
  RAIL_WINDOW,
  codePointLength,
  type Intent,
  type Load,
  type ManualRunAnnouncement,
  type ManualRunCaseView,
  type RailRow,
  type RecordBlock,
  type RefCheck,
  type ResultStatus,
  type RunHeader,
} from './manual-run.model';

/** One case's unsaved work held in memory only. */
export interface RunDraft {
  readonly note: string;
  readonly intent: Intent | null;
}

export interface RunState {
  readonly runId: string | null;
  readonly header: RunHeader | null;
  readonly status: Load;
  readonly loadError: ApiError | null;
  readonly pagesError: ApiError | null;
  readonly allLoaded: boolean;
  readonly activePosition: number;
  readonly railPage: number;
  readonly cases: Readonly<Record<number, ManualRunCaseView>>;
  readonly draftStates: Readonly<Record<string, RunDraft>>;
  readonly releaseCheck: RefCheck;
  readonly lost: boolean;
  readonly closedByOther: boolean;
  readonly announcement: ManualRunAnnouncement | null;
  /** The caller's membership, as the server stamped it on a result recorded on this page. */
  readonly ownMembershipId: string | null;
}

export const EMPTY_RUN_STATE: RunState = {
  runId: null,
  header: null,
  status: 'idle',
  loadError: null,
  pagesError: null,
  allLoaded: false,
  activePosition: 1,
  railPage: 1,
  cases: {},
  draftStates: {},
  releaseCheck: { kind: 'idle' },
  lost: false,
  closedByOther: false,
  announcement: null,
  ownMembershipId: null,
};

/** A fetch the case array came from: the cursor it used and the limit it asked for. */
export interface PageEntry {
  readonly cursor: string | null;
  readonly limit: number;
}

/** One frozen record intent (one press = one intent); the page keeps one per run case. */
export interface FrozenRecord {
  readonly runCaseId: string;
  readonly key: string;
  readonly body: RecordManualResultRequest;
}

export interface RunIo {
  loadAbort: AbortController | null;
  walkAbort: AbortController | null;
  refreshAbort: AbortController | null;
  headerAbort: AbortController | null;
  releaseAbort: AbortController | null;
  recordAbort: AbortController | null;
  bindAbort: AbortController | null;
  readonly bindIntent: KeyedIntent;
  readonly frozen: Map<string, FrozenRecord>;
  nextCursor: string | null;
  pages: PageEntry[];
  readonly casePage: Map<number, number>;
  waitingForAll: boolean;
  loadSeq: number;
  /** Counts saved results; a page read started before a save re-reads the state after it. */
  saveSeq: number;
  /** The project of the URL the run was opened under; a run of another one is never shown. */
  projectId: string | null;
}

export function abortRunCalls(io: RunIo): void {
  for (const call of [
    io.loadAbort,
    io.walkAbort,
    io.refreshAbort,
    io.headerAbort,
    io.releaseAbort,
    io.recordAbort,
    io.bindAbort,
  ]) {
    call?.abort();
  }
  io.recordAbort = null;
}

/** What a run that does not exist answers; a run of another project is shown the same way. */
export const UNKNOWN_RUN: ApiError = {
  kind: 'not_found',
  status: 404,
  code: 'not_found',
  message: 'not_found',
  requestId: null,
  retryable: false,
  details: [],
  retryAfterSeconds: null,
};

export function createRunIo(): RunIo {
  return {
    loadAbort: null,
    walkAbort: null,
    refreshAbort: null,
    headerAbort: null,
    releaseAbort: null,
    recordAbort: null,
    bindAbort: null,
    bindIntent: new KeyedIntent(),
    frozen: new Map(),
    nextCursor: null,
    pages: [],
    casePage: new Map(),
    waitingForAll: false,
    loadSeq: 0,
    saveSeq: 0,
    projectId: null,
  };
}

/** The request body of one record intent: frozen at press, with the note and the ready file ids. */
export function recordBody(
  runCaseId: string,
  status: ResultStatus,
  note: string,
  artifactIds: readonly string[],
): RecordManualResultRequest {
  const blank = note.trim() === '';
  return {
    run_case_id: runCaseId,
    status,
    ...(blank ? {} : { note }),
    ...(artifactIds.length === 0 ? {} : { artifact_ids: [...artifactIds] }),
  };
}

/** The 50-row rail window that holds a position. */
export function railPageOf(position: number): number {
  return Math.floor((Math.max(1, position) - 1) / RAIL_WINDOW) + 1;
}

/** A typed error raised before any request of this page. */
export function localError(code: string): ApiError {
  return {
    kind: 'unexpected',
    status: 0,
    code,
    message: code,
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
  };
}

/** The first case of the loaded page without a result, else case 1. */
export function firstOpenPosition(
  total: number,
  cases: Readonly<Record<number, ManualRunCaseView>>,
): number {
  const window = Math.min(total, RAIL_WINDOW);
  for (let position = 1; position <= window; position += 1) {
    const view = cases[position];
    if (view !== undefined && view.latestResult === null) return position;
  }
  return 1;
}

/** The 50-row rail window of one page; unloaded positions are placeholder rows. */
export function railRowsOf(
  railPage: number,
  total: number,
  cases: Readonly<Record<number, ManualRunCaseView>>,
  drafts: Readonly<Record<string, RunDraft>>,
): readonly RailRow[] {
  const first = (Math.max(1, railPage) - 1) * RAIL_WINDOW + 1;
  const last = Math.min(total, first + RAIL_WINDOW - 1);
  const rows: RailRow[] = [];
  for (let position = first; position <= last; position += 1) {
    const view = cases[position];
    if (view === undefined) {
      rows.push({
        position,
        runCaseId: `pending-${position}`,
        title: '',
        status: null,
        unconfirmed: false,
        loaded: false,
      });
      continue;
    }
    const draft = drafts[view.runCaseId];
    const latest = view.latestResult?.status ?? null;
    rows.push({
      position,
      runCaseId: view.runCaseId,
      title: view.case.title,
      status: latest,
      unconfirmed: draft?.intent?.state === 'unknown',
      loaded: true,
    });
  }
  return rows;
}

/** What the result bar blocks on for one draft; null when a press can send. */
export function recordBlockOf(
  note: string,
  intent: Intent | null | undefined,
  blockingFiles: number,
): RecordBlock | null {
  if (intent?.state === 'sending') return { kind: 'sending' };
  if (intent?.state === 'unknown') return { kind: 'unconfirmed' };
  if (codePointLength(note) > NOTE_MAX) return { kind: 'note-too-long' };
  if (blockingFiles > 0) return { kind: 'files', count: blockingFiles };
  return null;
}

/** Counts of unsent work that a close or lost right cannot save any more. */
export function draftHasWork(draft: RunDraft | undefined, fileCount: number): boolean {
  if (draft === undefined) return fileCount > 0;
  return draft.note.trim() !== '' || draft.intent !== null || fileCount > 0;
}
