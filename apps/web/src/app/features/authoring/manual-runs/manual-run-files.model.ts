// Shared types and pure helpers of the evidence-files pipeline: the job kept outside state (the
// signed URL never becomes a signal), the failure mapping and the one-shot browser delivery.
import type { ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import {
  fileKindFor,
  mediaTypeOf,
  type FileItem,
  type FileKind,
  type FilePhase,
  type FileProblem,
} from './manual-run.model';

/** Why a download press did not deliver a file. */
export type DownloadProblem =
  | { readonly kind: 'sensitivity-forbidden'; readonly error: ApiError }
  | { readonly kind: 'not-ready'; readonly error: ApiError }
  | { readonly kind: 'failed'; readonly error: ApiError };

/** What the files pipeline tells the run store beside its own signals. */
export interface ManualRunFilesHandlers {
  readonly onClosed: () => void;
  readonly onAccessLost: (error: ApiError) => void;
  readonly onSettled: (item: FileItem) => void;
  readonly onDownloadStarted: () => void;
}

export interface FileLimitNotice {
  readonly runCaseId: string;
  readonly max: number;
}

export interface FilesState {
  readonly runId: string | null;
  readonly byCase: Readonly<Record<string, readonly FileItem[]>>;
  readonly limitNotice: FileLimitNotice | null;
  readonly downloadProblem: DownloadProblem | null;
  readonly downloading: string | null;
  /** The artifact whose download was handed to the browser; never that it finished. */
  readonly downloadStarted: string | null;
}

export const EMPTY_FILES: FilesState = {
  runId: null,
  byCase: {},
  limitNotice: null,
  downloadProblem: null,
  downloading: null,
  downloadStarted: null,
};

/** One file's upload, outside the signal graph: the signed URL never becomes state. */
export interface UploadJob {
  readonly file: File;
  readonly runCaseId: string;
  readonly localId: string;
  readonly kind: FileKind;
  readonly mediaType: string;
  abort: AbortController;
  resume: 'url' | 'send' | 'complete';
  readonly uploadIntent: KeyedIntent;
  readonly completeIntent: KeyedIntent;
  artifactId: string | null;
  url: string | null;
  headers: Readonly<Record<string, string>> | null;
  expiresAt: number | null;
  sameOrigin: boolean;
}

export interface ItemChanges {
  readonly phase: FilePhase;
  readonly progress: number | null;
  readonly problem?: FileProblem;
  readonly artifactId?: string;
  readonly scanPending?: boolean;
}

export interface FilesIo {
  readonly jobs: Map<string, UploadJob>;
  handlers: ManualRunFilesHandlers | null;
  downloadAbort: AbortController | null;
  seq: number;
}

export function createFilesIo(): FilesIo {
  return { jobs: new Map(), handlers: null, downloadAbort: null, seq: 0 };
}

/** One item's next phase; null when the case no longer holds that local id. */
export function itemChange(
  current: readonly FileItem[],
  localId: string,
  changes: ItemChanges,
): readonly FileItem[] | null {
  const index = current.findIndex((item) => item.localId === localId);
  const base = current[index];
  if (index < 0 || base === undefined) return null;
  const next: FileItem = {
    localId: base.localId,
    name: base.name,
    bytes: base.bytes,
    kind: base.kind,
    phase: changes.phase,
    progress: changes.progress,
    ...(changes.problem === undefined ? {} : { problem: changes.problem }),
    ...(changes.artifactId === undefined ? {} : { artifactId: changes.artifactId }),
    ...(changes.scanPending === undefined ? {} : { scanPending: changes.scanPending }),
  };
  const copy = [...current];
  copy[index] = next;
  return copy;
}

export function problemOf(
  reason: FileProblem['reason'],
  code: string | null = null,
  retryAfterSeconds: number | null = null,
): FileProblem {
  return { reason, code, retryAfterSeconds };
}

export function isExpired(job: UploadJob, now = Date.now()): boolean {
  return job.expiresAt !== null && Number.isFinite(job.expiresAt) && now >= job.expiresAt;
}

/** Maps an upload refusal to its problem; null when the error is not a definitive refusal. */
export function refusalOf(error: ApiError): FileProblem | null {
  // The contract answers a used-up quota with 429; it must not read as a rate limit.
  if (error.code === 'quota_exceeded') return problemOf('quota', error.code);
  if (error.kind === 'payload_too_large' || error.status === 413) {
    return problemOf('too_large', error.code);
  }
  if (error.status !== 422) return null;
  switch (error.code) {
    case 'checksum_invalid':
      return problemOf('checksum', error.code);
    case 'size_out_of_range':
      return problemOf('size_out_of_range', error.code);
    case 'kind_disabled':
      return problemOf('kind_disabled', error.code);
    case 'media_type_not_allowed':
    case 'kind_unknown':
      return problemOf('type_not_allowed', error.code);
    case 'quota_exceeded':
      return problemOf('quota', error.code);
    default:
      return problemOf('type_not_allowed', error.code);
  }
}

/**
 * Upload failures that keep the same job for a retry. `url` retries the upload-url request with
 * the same key, `send` retries the PUT, `complete` retries the complete request.
 */
export function retryableUpload(error: ApiError): boolean {
  if (refusalOf(error) !== null) return false;
  if (error.kind === 'rate_limited' || error.kind === 'unavailable') return true;
  return (
    error.kind === 'network' ||
    error.kind === 'timeout' ||
    error.status >= 500 ||
    error.status === 0
  );
}

/** Maps a refused download press to its problem. */
export function downloadProblemOf(failure: ApiError): DownloadProblem {
  if (failure.code === 'sensitivity_forbidden')
    return { kind: 'sensitivity-forbidden', error: failure };
  if (failure.code === 'artifact_state_conflict') return { kind: 'not-ready', error: failure };
  return { kind: 'failed', error: failure };
}

/**
 * Hands a presigned GET URL to the browser once, in a new tab without opener or referrer. The URL
 * is never fetched, stored, logged or put in the app address bar.
 */
export function deliver(url: string, document: Document): void {
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.target = '_blank';
  anchor.rel = 'noopener noreferrer';
  anchor.referrerPolicy = 'no-referrer';
  anchor.style.display = 'none';
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
}

/** One chosen file as its list item, plus the upload job when the file may be sent. */
export function stagedFile(
  file: File,
  runCaseId: string,
  localId: string,
): { readonly item: FileItem; readonly job: UploadJob | null } {
  const kind = fileKindFor(file);
  const base = { localId, name: file.name, bytes: file.size, progress: null };
  if (kind === null) {
    const problem = problemOf('type_not_allowed');
    return { item: { ...base, kind: null, phase: 'refused', problem }, job: null };
  }
  if (file.size === 0) {
    return { item: { ...base, kind, phase: 'refused', problem: problemOf('empty') }, job: null };
  }
  const job: UploadJob = {
    file,
    runCaseId,
    localId,
    kind,
    mediaType: mediaTypeOf(file),
    abort: new AbortController(),
    resume: 'url',
    uploadIntent: new KeyedIntent(),
    completeIntent: new KeyedIntent(),
    artifactId: null,
    url: null,
    headers: null,
    expiresAt: null,
    sameOrigin: false,
  };
  return { item: { ...base, kind, phase: 'selecting' }, job };
}
