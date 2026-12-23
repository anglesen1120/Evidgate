// Pure types and rules of the requirement attachment: which file may be sent under the limits the
// server supplied, what each failure means, and the checksum the upload is signed for. Nothing
// here calls the API or reads a signal. No limit is written here: every cap comes from the policy.
import type { AuthoringInputUploadPolicy } from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';

export type AttachmentKind = 'requirement_document' | 'requirement_image';
export type IntakeDocumentKind = 'docx' | 'pdf';

export type AttachmentPhase =
  | 'empty'
  | 'preparing'
  | 'uploading'
  | 'completing'
  | 'scanning'
  | 'cancelling'
  | 'ready'
  | 'failed';

export type AttachmentReason =
  // Refused here or by the server before any byte moved.
  | 'empty_file'
  | 'oversized'
  | 'unsupported_type'
  | 'kind_disabled'
  | 'quota'
  | 'denied'
  | 'rate_limited'
  | 'request_refused'
  // Failures of the transfer or of the calls around it.
  | 'read_failed'
  | 'api_failed'
  | 'storage_blocked'
  | 'storage_refused'
  | 'storage_stalled'
  | 'scan_delayed'
  // The server examined the file and refused it.
  | 'rejected';

export interface AttachmentProblem {
  readonly reason: AttachmentReason;
  /** The server's code, kept as text; null when nothing named one. */
  readonly code: string | null;
  /** The cap the file exceeded, when this browser checked it against the policy. */
  readonly capBytes: number | null;
  readonly retryAfterSeconds: number | null;
}

export interface AttachmentFile {
  readonly name: string;
  readonly bytes: number;
  /** The declared media type; empty when neither the browser nor the name gave one. */
  readonly mediaType: string;
  /** Null when the file was refused before a kind could be given to it. */
  readonly kind: AttachmentKind | null;
}

export type FileVerdict =
  | { readonly ok: true; readonly kind: AttachmentKind; readonly mediaType: string }
  | { readonly ok: false; readonly mediaType: string; readonly problem: AttachmentProblem };

const PDF = 'application/pdf';
const DOCX = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';

/** Used only when the browser reports no type; the server sniffs the bytes in every case. */
const TYPE_BY_EXTENSION: Readonly<Record<string, string>> = {
  docx: DOCX,
  pdf: PDF,
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  webp: 'image/webp',
};

const TYPE_LABELS: Readonly<Record<string, string>> = {
  [DOCX]: 'DOCX',
  [PDF]: 'PDF',
  'image/png': 'PNG',
  'image/jpeg': 'JPEG',
  'image/webp': 'WebP',
};

export function typeLabel(mediaType: string): string {
  return TYPE_LABELS[mediaType] ?? mediaType;
}

export function intakeKindOf(mediaType: string): IntakeDocumentKind {
  return mediaType === PDF ? 'pdf' : 'docx';
}

export function problemOf(
  reason: AttachmentReason,
  extra: Partial<Omit<AttachmentProblem, 'reason'>> = {},
): AttachmentProblem {
  return { reason, code: null, capBytes: null, retryAfterSeconds: null, ...extra };
}

/** Whether one chosen file may be sent, judged only against what the policy says. */
export function classifyFile(
  policy: AuthoringInputUploadPolicy,
  file: { readonly name: string; readonly type: string; readonly size: number },
): FileVerdict {
  const extension = file.name.slice(file.name.lastIndexOf('.') + 1).toLowerCase();
  const mediaType = file.type !== '' ? file.type : (TYPE_BY_EXTENSION[extension] ?? '');
  const refused = (problem: AttachmentProblem): FileVerdict => ({
    ok: false,
    mediaType,
    problem,
  });
  const entry = policy.kinds.find((kind) => kind.media_types.includes(mediaType));
  if (entry === undefined) return refused(problemOf('unsupported_type'));
  if (!entry.enabled) return refused(problemOf('kind_disabled'));
  if (file.size === 0) return refused(problemOf('empty_file'));
  if (file.size > entry.max_bytes) {
    return refused(problemOf('oversized', { capBytes: entry.max_bytes }));
  }
  return { ok: true, kind: entry.kind, mediaType };
}

const RETRYABLE: Partial<Record<AttachmentReason, true>> = {
  rate_limited: true,
  read_failed: true,
  api_failed: true,
  storage_blocked: true,
  storage_refused: true,
  storage_stalled: true,
  scan_delayed: true,
};

/** True when sending or checking the same file again can end differently. */
export function canRetry(problem: AttachmentProblem): boolean {
  return RETRYABLE[problem.reason] === true;
}

/** Refusals the server names by its error code. A size outside the range is a size not above zero. */
const REFUSED_REASONS: Readonly<Record<string, AttachmentReason>> = {
  quota_exceeded: 'quota',
  kind_disabled: 'kind_disabled',
  media_type_not_allowed: 'unsupported_type',
  size_out_of_range: 'empty_file',
  payload_too_large: 'oversized',
};

/** Reduces one failed call of the upload flow to the state the screen shows. */
export function problemFromError(error: ApiError): AttachmentProblem {
  const { code, retryAfterSeconds } = error;
  const named = REFUSED_REASONS[code];
  if (named !== undefined) return problemOf(named, { code });
  if (error.kind === 'forbidden') return problemOf('denied', { code });
  if (error.kind === 'payload_too_large') return problemOf('oversized', { code });
  if (error.kind === 'rate_limited') {
    return problemOf('rate_limited', { code, retryAfterSeconds });
  }
  return problemOf(error.retryable ? 'api_failed' : 'request_refused', {
    code,
    retryAfterSeconds,
  });
}

/** The `sha256:<hex>` form the upload request declares and the server verifies. */
export async function sha256Of(file: Blob): Promise<string> {
  const digest = await crypto.subtle.digest('SHA-256', await file.arrayBuffer());
  const hex = Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, '0'));
  return `sha256:${hex.join('')}`;
}

/** A byte count in the unit a person reads it in: bytes, KB or MB (1024 based). */
export function formatBytes(bytes: number, locale: string): string {
  const unit = bytes < 1024 ? 'byte' : bytes < 1_048_576 ? 'kilobyte' : 'megabyte';
  const value = unit === 'byte' ? bytes : unit === 'kilobyte' ? bytes / 1024 : bytes / 1_048_576;
  return new Intl.NumberFormat(locale, {
    style: 'unit',
    unit,
    // The short form of a byte count has no plural ("18 byte").
    unitDisplay: unit === 'byte' ? 'long' : 'short',
    maximumFractionDigits: 1,
  }).format(value);
}
