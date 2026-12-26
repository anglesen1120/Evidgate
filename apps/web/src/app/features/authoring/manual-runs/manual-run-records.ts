// The recording half of the run store: one press freezes one intent (key, case, status, note,
// ready artifact ids), a 2xx moves the count and clears the draft, a definitive refusal keeps the
// draft, and an unknown outcome keeps the frozen key and body for an identical retry.
import type { ManualResultDto, RecordManualResultRequest } from '@evidgate/sdk';

import type { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createIntent } from '../../../core/http/intent';
import {
  countMove,
  isAccessLost,
  isArtifactUnavailable,
  isIdempotencyConflict,
  isRunClosed,
  isUnknownOutcome,
  type Intent,
  type ManualRunAnnouncement,
  type ManualRunCaseView,
  type OutcomeCounts,
  type RecordBlock,
  type ResultStatus,
  type RunHeader,
} from './manual-run.model';
import {
  recordBlockOf,
  recordBody,
  type RunDraft,
  type RunIo,
  type RunState,
} from './manual-run-run.model';

/** What the recording actions need from the evidence-files store. */
export interface RecordFiles {
  clear(runCaseId: string): void;
  blocking(runCaseId: string): number;
  readyIds(runCaseId: string): readonly string[];
  markUnavailable(runCaseId: string): void;
}

/** What the recording actions read and change on the run store. */
export interface RecordHost {
  readonly data: ManualRunsDataService;
  readonly files: RecordFiles;
  readonly io: RunIo;
  runId(): string | null;
  header(): RunHeader | null;
  counts(): OutcomeCounts;
  activeCase(): ManualRunCaseView | null;
  readOnly(): boolean;
  cases(): Readonly<Record<number, ManualRunCaseView>>;
  draftStates(): Readonly<Record<string, RunDraft>>;
  patch(partial: Partial<RunState>): void;
  say(announcement: ManualRunAnnouncement): void;
  setDraft(runCaseId: string, draft: RunDraft | null): void;
  setIntent(runCaseId: string, intent: Intent | null): void;
  markClosedByOther(): void;
  refreshCurrentPage(): Promise<boolean>;
}

export interface RecordActions {
  setNote(text: string): void;
  record(status: ResultStatus): void;
  retry(): void;
  reread(): Promise<void>;
  refreshCase(): Promise<void>;
}

function current(host: RecordHost): RunDraft {
  const view = host.activeCase();
  return (
    (view === null ? undefined : host.draftStates()[view.runCaseId]) ?? { note: '', intent: null }
  );
}

function applySaved(host: RecordHost, view: ManualRunCaseView, result: ManualResultDto): void {
  const cases: Record<number, ManualRunCaseView> = { ...host.cases() };
  const existing = cases[view.position] ?? view;
  cases[view.position] = { ...existing, latestResult: result };
  const counts = countMove(host.counts(), existing.latestResult?.status ?? null, result.status);
  const header = host.header();
  host.patch({
    cases,
    ownMembershipId: result.executed_by,
    ...(header === null ? {} : { header: { ...header, counts } }),
  });
  host.setDraft(view.runCaseId, null);
  host.files.clear(view.runCaseId);
  // A page read that started before this save must not put the older result back.
  host.io.saveSeq += 1;
  host.io.refreshAbort?.abort();
  host.say({ kind: 'saved', status: result.status, notExecuted: counts.not_executed });
}

function handleFailure(
  host: RecordHost,
  view: ManualRunCaseView,
  status: ResultStatus,
  error: ApiError,
): void {
  const refused: Intent = { status, state: 'refused', error };
  if (isUnknownOutcome(error)) {
    host.setIntent(view.runCaseId, { status, state: 'unknown', error });
    host.say({ kind: 'unknown' });
    return;
  }
  host.io.frozen.delete(view.runCaseId);
  host.setIntent(view.runCaseId, refused);
  host.say({ kind: 'refused' });
  if (isRunClosed(error)) {
    host.markClosedByOther();
  } else if (isAccessLost(error)) {
    host.patch({ lost: true });
  } else if (isArtifactUnavailable(error)) {
    host.files.markUnavailable(view.runCaseId);
  } else if (isIdempotencyConflict(error)) {
    void host.refreshCurrentPage();
  }
}

async function deliver(
  host: RecordHost,
  runId: string,
  view: ManualRunCaseView,
  status: ResultStatus,
  key: string,
  body: RecordManualResultRequest,
): Promise<void> {
  const abort = new AbortController();
  host.io.recordAbort = abort;
  host.setIntent(view.runCaseId, { status, state: 'sending' });
  host.say({ kind: 'sending', status });
  try {
    const result = await host.data.record(runId, body, key, abort.signal);
    if (abort.signal.aborted) return;
    host.io.recordAbort = null;
    host.io.frozen.delete(view.runCaseId);
    applySaved(host, view, result);
  } catch (error) {
    if (abort.signal.aborted) return;
    host.io.recordAbort = null;
    if (!isApiRequestError(error)) throw error;
    handleFailure(host, view, status, error.error);
  }
}

function blocked(host: RecordHost, view: ManualRunCaseView, draft: RunDraft): RecordBlock | null {
  return recordBlockOf(draft.note, draft.intent, host.files.blocking(view.runCaseId));
}

function setNote(host: RecordHost, text: string): void {
  const view = host.activeCase();
  if (view === null || host.readOnly()) return;
  const draft = current(host);
  if (draft.intent?.state === 'sending' || draft.intent?.state === 'unknown') return;
  const intent = draft.intent?.state === 'refused' ? null : draft.intent;
  host.setDraft(view.runCaseId, { note: text, intent });
}

function record(host: RecordHost, status: ResultStatus): void {
  const runId = host.runId();
  const view = host.activeCase();
  if (runId === null || view === null || host.readOnly()) return;
  if (host.io.recordAbort !== null) {
    host.say({ kind: 'still-saving' });
    return;
  }
  const draft = current(host);
  if (draft.intent?.state === 'unknown') return;
  if (blocked(host, view, draft) !== null) return;
  const body = recordBody(view.runCaseId, status, draft.note, host.files.readyIds(view.runCaseId));
  const key = createIntent().idempotencyKey;
  host.io.frozen.set(view.runCaseId, { runCaseId: view.runCaseId, key, body });
  void deliver(host, runId, view, status, key, body);
}

function retry(host: RecordHost): void {
  const runId = host.runId();
  const view = host.activeCase();
  const frozen = view === null ? undefined : host.io.frozen.get(view.runCaseId);
  if (runId === null || view === null || frozen === undefined) return;
  if (host.readOnly()) return;
  if (host.io.recordAbort !== null) {
    host.say({ kind: 'still-saving' });
    return;
  }
  if (host.draftStates()[view.runCaseId]?.intent?.state !== 'unknown') return;
  void deliver(host, runId, view, frozen.body.status, frozen.key, frozen.body);
}

async function reread(host: RecordHost): Promise<void> {
  const view = host.activeCase();
  if (view === null) return;
  const intent = host.draftStates()[view.runCaseId]?.intent;
  const conflict = intent?.state === 'refused' && isIdempotencyConflict(intent.error);
  if (intent?.state !== 'unknown' && !conflict) return;
  const ok = await host.refreshCurrentPage();
  if (!ok) return;
  // A press made while the read was running owns its own retry key and intent.
  if (host.draftStates()[view.runCaseId]?.intent !== intent) return;
  host.io.frozen.delete(view.runCaseId);
  host.setIntent(view.runCaseId, null);
}

export function createRecordActions(host: RecordHost): RecordActions {
  return {
    setNote: (text) => setNote(host, text),
    record: (status) => record(host, status),
    retry: () => retry(host),
    reread: () => reread(host),
    refreshCase: async () => {
      await host.refreshCurrentPage();
    },
  };
}
