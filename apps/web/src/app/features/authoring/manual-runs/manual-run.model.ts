// Shared types and pure helpers of the manual execution screens.
// Nothing here calls the API, reads a signal, formats copy or touches the DOM; every text a store
// emits is a typed value (announcement, problem, refusal) that a template turns into words.
import type {
  ManualOutcomeCountsDto,
  ManualResultDto,
  ManualResultFileDto,
  ManualRunCaseDto,
  ManualRunDetailDto,
} from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';

export type Load = 'idle' | 'loading' | 'ready' | 'error';
export type ResultStatus = 'passed' | 'failed' | 'blocked' | 'skipped';
export type RunState = 'open' | 'closed';

/** Permission codes the manual-run screens read. */
export const MANUAL_RUN_WRITE = 'manual_run:write';
export const AUTHORING_READ = 'authoring:read';
export const AUTHORING_WRITE = 'authoring:write';
export const ARTIFACT_READ = 'artifact:read';

/** Code-point limits the server also enforces; counted in code points, never UTF-16 units. */
export const NAME_MAX = 200;
export const BUILD_LABEL_MAX = 128;
export const NOTE_MAX = 4_000;
export const FILE_MAX = 10;
export const CASE_SELECT_MAX = 500;
export const REQUIREMENT_SELECT_MAX = 50;

/** Paging: the first read, the follow-up pages, and the rail window. */
export const FIRST_PAGE_LIMIT = 50;
export const FOLLOW_PAGE_LIMIT = 200;
export const RAIL_WINDOW = 50;

/** Counts of one run or one summary row, as the server serves them. */
export type OutcomeCounts = Readonly<ManualOutcomeCountsDto>;

export const EMPTY_COUNTS: OutcomeCounts = {
  total: 0,
  passed: 0,
  failed: 0,
  blocked: 0,
  skipped: 0,
  not_executed: 0,
};

/** Code points of a string; a surrogate pair counts once. */
export function codePointLength(text: string): number {
  return [...text].length;
}

/** One reference checked before a write; `label` is server text (a name, a key + revision). */
export interface RefCheck {
  readonly kind:
    | 'idle'
    | 'checking'
    | 'active'
    | 'draft'
    | 'environment'
    | 'not-found'
    | 'unreadable'
    | 'failed';
  readonly label?: string;
}

export const REF_IDLE: RefCheck = { kind: 'idle' };

/** A UUID-shaped id: the form's own format check before any read is sent. */
export function isUuid(value: string): boolean {
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
}

/** Reduces a read of `/releases/{id}` to the field's state. */
export function releaseCheckOf(
  result: { readonly name: string; readonly state: 'draft' | 'active' } | null,
  failure: ApiError | null,
): RefCheck {
  if (result !== null) {
    return { kind: result.state === 'active' ? 'active' : 'draft', label: result.name };
  }
  if (failure === null) return REF_IDLE;
  if (failure.kind === 'not_found') return { kind: 'not-found' };
  if (failure.kind === 'forbidden' || failure.kind === 'unauthenticated') {
    return { kind: 'unreadable' };
  }
  return { kind: 'failed' };
}

/** Reduces a read of `/environment-revisions/{id}` to the field's state. */
export function environmentCheckOf(
  result: { readonly environment_key: string; readonly revision_no: number } | null,
  failure: ApiError | null,
): RefCheck {
  if (result !== null) {
    return { kind: 'environment', label: `${result.environment_key} · ${result.revision_no}` };
  }
  if (failure === null) return REF_IDLE;
  if (failure.kind === 'not_found') return { kind: 'not-found' };
  if (failure.kind === 'forbidden' || failure.kind === 'unauthenticated') {
    return { kind: 'unreadable' };
  }
  return { kind: 'failed' };
}

/** Outcome of one record intent as the record panel shows it. */
export interface Intent {
  readonly status: ResultStatus;
  readonly state: 'sending' | 'unknown' | 'refused';
  /** The refusal the server or the transport gave, when there was one. */
  readonly error?: ApiError;
}

export type FileKind = 'screenshot' | 'video' | 'trace';

export type FilePhase =
  | 'selecting'
  | 'uploading'
  | 'scanning'
  | 'ready'
  | 'refused'
  | 'failed'
  | 'expired'
  | 'unavailable';

export type FileProblemReason =
  | 'empty'
  | 'too_large'
  | 'type_not_allowed'
  | 'kind_disabled'
  | 'checksum'
  | 'size_out_of_range'
  | 'quota'
  | 'rate_limited'
  | 'rejected'
  | 'expired'
  | 'unavailable'
  | 'forbidden'
  | 'unreadable'
  | 'failed';

export interface FileProblem {
  readonly reason: FileProblemReason;
  /** The server's error code as text; null when the browser refused locally. */
  readonly code: string | null;
  readonly retryAfterSeconds: number | null;
}

export interface FileItem {
  readonly localId: string;
  readonly name: string;
  readonly bytes: number;
  readonly kind: FileKind | null;
  readonly phase: FilePhase;
  readonly progress: number | null;
  /** True when `complete` answered state ready with scan_state pending. */
  readonly scanPending?: boolean;
  readonly problem?: FileProblem;
  readonly artifactId?: string;
}

/** A file whose bytes or check is still being worked on; recording refuses while any exists. */
export const FILE_BLOCKING: Readonly<Record<FilePhase, true | undefined>> = {
  selecting: true,
  uploading: true,
  scanning: true,
  ready: undefined,
  refused: true,
  failed: true,
  expired: true,
  unavailable: true,
};

/** A file that may be linked to the next result. */
export function isReadyFile(file: FileItem): boolean {
  return file.phase === 'ready' && file.artifactId !== undefined;
}

const TYPE_BY_EXTENSION: Readonly<Record<string, string>> = {
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  webp: 'image/webp',
  gif: 'image/gif',
  mp4: 'video/mp4',
  webm: 'video/webm',
  mov: 'video/quicktime',
  zip: 'application/zip',
};

/** The declared media type, or the one the file name implies when the browser reports none. */
export function mediaTypeOf(file: { readonly type: string; readonly name: string }): string {
  if (file.type !== '') return file.type.toLowerCase();
  const extension = file.name.slice(file.name.lastIndexOf('.') + 1).toLowerCase();
  return TYPE_BY_EXTENSION[extension] ?? '';
}

/** Kind by media type (image/* screenshot, video/* video, zip trace); null when not allowed. */
export function fileKindFor(file: {
  readonly type: string;
  readonly name: string;
}): FileKind | null {
  const type = mediaTypeOf(file);
  if (type.startsWith('image/')) return 'screenshot';
  if (type.startsWith('video/')) return 'video';
  const isZip =
    type === 'application/zip' ||
    type === 'application/x-zip-compressed' ||
    type === 'application/x-zip';
  return isZip ? 'trace' : null;
}

/** What a linked file on the latest result shows, from its server state and scan state. */
export type LinkedFileState =
  'available' | 'scanning' | 'blocked' | 'refused' | 'expired' | 'unfinished';

export function linkedFileState(file: ManualResultFileDto): LinkedFileState {
  if (file.state === 'ready') {
    if (file.scan_state === 'clean') return 'available';
    if (file.scan_state === 'flagged') return 'blocked';
    return 'scanning';
  }
  if (file.state === 'rejected') return 'refused';
  if (file.state === 'pending_delete' || file.state === 'deleted') return 'expired';
  return 'unfinished';
}

/** A step as the pinned content carries it; parsed defensively from the stored JSON. */
export interface PinnedStep {
  readonly no: number;
  readonly action: string;
  readonly expected: string;
  readonly data: string | null;
}

/** The pinned case content the run renders (title, preconditions and steps with their results). */
export interface PinnedCase {
  readonly title: string;
  readonly code: string | null;
  readonly precondition: string | null;
  readonly description: string | null;
  readonly steps: readonly PinnedStep[];
}

function textOf(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

/** `value` is the stored steps document, `{"steps":[…]}`, not the array itself. */
function parseSteps(value: unknown): readonly PinnedStep[] {
  if (value === null || typeof value !== 'object') return [];
  const list = (value as Readonly<Record<string, unknown>>)['steps'];
  if (!Array.isArray(list)) return [];
  const steps: PinnedStep[] = [];
  let index = 0;
  for (const entry of list as readonly unknown[]) {
    index += 1;
    if (entry === null || typeof entry !== 'object') continue;
    const record = entry as Readonly<Record<string, unknown>>;
    const action = textOf(record['action']) ?? '';
    const expected = textOf(record['expected']) ?? '';
    const no =
      typeof record['no'] === 'number' && Number.isFinite(record['no']) ? record['no'] : index;
    steps.push({ no, action, expected, data: textOf(record['data']) });
  }
  return steps;
}

/** Parses the pinned case JSON; missing or malformed members become empty text, never an error. */
export function parsePinnedCase(content: Readonly<Record<string, unknown>>): PinnedCase {
  return {
    title: textOf(content['title']) ?? '',
    code: textOf(content['code']),
    precondition: textOf(content['precondition']),
    description: textOf(content['description']),
    steps: parseSteps(content['steps']),
  };
}

/** One case as the run page renders it, with its pinned text and its latest result. */
export interface ManualRunCaseView {
  readonly runCaseId: string;
  readonly manualTestCaseId: string;
  readonly authoringVersionId: string;
  readonly versionNo: number;
  readonly position: number;
  readonly case: PinnedCase;
  readonly latestResult: ManualResultDto | null;
}

export function caseViewOf(dto: ManualRunCaseDto): ManualRunCaseView {
  return {
    runCaseId: dto.run_case_id,
    manualTestCaseId: dto.manual_test_case_id,
    authoringVersionId: dto.authoring_version_id,
    versionNo: dto.version_no,
    position: dto.position,
    case: parsePinnedCase(dto.content),
    latestResult: dto.latest_result,
  };
}

/** One row of the case rail's 50-row window. */
export interface RailRow {
  readonly position: number;
  readonly runCaseId: string;
  readonly title: string;
  readonly status: ResultStatus | null;
  readonly unconfirmed: boolean;
  readonly loaded: boolean;
}

/** One case's unsaved work; stays in memory only. */
export interface DraftEntry {
  readonly note: string;
  readonly files: readonly FileItem[];
  readonly intent: Intent | null;
}

/** What a leave or close warning names: a case with a draft that no 2xx saved. */
export interface UnsentItem {
  readonly runCaseId: string;
  readonly position: number;
  readonly title: string;
  readonly status: ResultStatus | null;
  readonly note: string;
  readonly fileNames: readonly string[];
}

/** State of the run header as the page shows it: the detail read with its read members. */
export interface RunHeader {
  readonly runId: string;
  readonly projectId: string;
  readonly name: string;
  readonly buildLabel: string;
  readonly state: RunState;
  readonly environmentRevisionId: string | null;
  readonly releaseId: string | null;
  readonly caseCount: number;
  readonly counts: OutcomeCounts;
  readonly createdAt: string;
  readonly closedAt: string | null;
  readonly manualEvidenceRevisionId: string | null;
  readonly contentHash: string | null;
}

export function headerOf(dto: ManualRunDetailDto): RunHeader {
  return {
    runId: dto.run_id,
    projectId: dto.project_id,
    name: dto.name,
    buildLabel: dto.build_label,
    state: dto.state,
    environmentRevisionId: dto.environment_revision_id,
    releaseId: dto.release_id,
    caseCount: dto.case_count,
    counts: dto.counts,
    createdAt: dto.created_at,
    closedAt: dto.closed_at,
    manualEvidenceRevisionId: dto.manual_evidence_revision_id,
    contentHash: dto.content_hash,
  };
}

/** Short typed status a run page announces; a template turns each kind into words (§9). */
export type ManualRunAnnouncement =
  | {
      readonly kind: 'case';
      readonly position: number;
      readonly total: number;
      readonly title: string;
      readonly status: ResultStatus | null;
    }
  | { readonly kind: 'sending'; readonly status: ResultStatus }
  | { readonly kind: 'saved'; readonly status: ResultStatus; readonly notExecuted: number }
  | { readonly kind: 'refused' }
  | { readonly kind: 'run-closed' }
  | { readonly kind: 'unknown' }
  | { readonly kind: 'file'; readonly name: string; readonly state: 'ready' | 'refused' | 'failed' }
  | { readonly kind: 'download-started' }
  | { readonly kind: 'bound' }
  | { readonly kind: 'closed' }
  | { readonly kind: 'all-loaded'; readonly total: number }
  | { readonly kind: 'still-saving' }
  | { readonly kind: 'still-loading' };

/** What a result bar shows when a result press must wait. */
export type RecordBlock =
  | { readonly kind: 'files'; readonly count: number }
  | { readonly kind: 'note-too-long' }
  | { readonly kind: 'sending' }
  | { readonly kind: 'unconfirmed' };

/** Why "Close run" is aria-disabled beside the header. */
export interface CloseBlock {
  readonly kind: 'sending' | 'unconfirmed';
  readonly count: number;
}

/** Outcome of binding a release to the run. */
export type BindOutcome =
  | { readonly kind: 'bound'; readonly releaseId: string }
  | { readonly kind: 'closed' }
  | { readonly kind: 'aborted' }
  | { readonly kind: 'unknown'; readonly error: ApiError }
  | { readonly kind: 'refused'; readonly error: ApiError };

/** Moves one count from `from` to `to`; `from` is null when the case had no result yet. */
export function countMove(
  counts: OutcomeCounts,
  from: ResultStatus | null,
  to: ResultStatus,
): OutcomeCounts {
  if (from === to) return counts;
  return {
    total: counts.total,
    passed: counts.passed - (from === 'passed' ? 1 : 0) + (to === 'passed' ? 1 : 0),
    failed: counts.failed - (from === 'failed' ? 1 : 0) + (to === 'failed' ? 1 : 0),
    blocked: counts.blocked - (from === 'blocked' ? 1 : 0) + (to === 'blocked' ? 1 : 0),
    skipped: counts.skipped - (from === 'skipped' ? 1 : 0) + (to === 'skipped' ? 1 : 0),
    not_executed: from === null ? counts.not_executed - 1 : counts.not_executed,
  };
}

/** Counts after a close receipt says how many cases still had no result at close. */
export function countsWithWithoutResult(
  counts: OutcomeCounts,
  withoutResult: number,
): OutcomeCounts {
  const notExecuted = Math.max(0, Math.min(counts.total, withoutResult));
  return { ...counts, not_executed: notExecuted };
}

/** 409 `manual_run_closed` on any write of this run. */
export function isRunClosed(error: ApiError | null | undefined): boolean {
  return error?.code === 'manual_run_closed' && error.status === 409;
}

/** 409 `idempotency_conflict`: this key was already used for a different request. */
export function isIdempotencyConflict(error: ApiError | null | undefined): boolean {
  return error?.kind === 'idempotency_conflict' || error?.code === 'idempotency_conflict';
}

/** 422 `artifact_ids` `artifact_unavailable`: a staged file may no longer be used. */
export function isArtifactUnavailable(error: ApiError | null | undefined): boolean {
  return (
    error?.status === 422 &&
    (error.code === 'artifact_unavailable' ||
      error.details.some(
        (detail) => detail.path === '/artifact_ids' && detail.reason === 'artifact_unavailable',
      ))
  );
}

/** The write right or the session is gone: the screen turns read-only and keeps the drafts. */
export function isAccessLost(error: ApiError | null | undefined): boolean {
  return (
    error?.kind === 'forbidden' || error?.kind === 'unauthenticated' || error?.kind === 'not_found'
  );
}

/**
 * The server or transport did not answer whether the write was stored: a retry must reuse the
 * frozen key and body. A definitive refusal (422, 412, 403, 404, 413) is not unknown.
 */
export function isUnknownOutcome(error: ApiError): boolean {
  return (
    error.kind === 'network' ||
    error.kind === 'timeout' ||
    error.kind === 'rate_limited' ||
    error.kind === 'unavailable' ||
    error.kind === 'unexpected'
  );
}
