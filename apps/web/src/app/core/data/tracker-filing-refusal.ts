// The refusals of filing a failed result as a tracker issue. The preview, create and read calls
// answer with closed server codes; every one the dialog words separately is a member here, so no
// component branches on a status or a code string.
import { isApiRequestError, type ApiError } from '../http/api-error';

type PlainFilingRefusalKind =
  /** 422: the result is not failed (any other status, or a blocked manual result). */
  | 'not_failed'
  /** 422: a newer result replaced this one. */
  | 'superseded'
  /** 422: the text still looks like a secret after redaction. */
  | 'content_refused'
  /** 409: the connection holds no write consent. */
  | 'write_disabled'
  /** 409: the connection must be authorised again. */
  | 'reauth_required'
  /** 409: the import selection names no single Jira project or Linear team. */
  | 'target_missing'
  /** 409: this deployment has no OAuth client for the tracker. */
  | 'provider_unavailable'
  /** 409: the content changed since the preview was read. */
  | 'preview_changed'
  /** 404: the source, the connection or the filing is unknown (or another project's). */
  | 'not_found'
  | 'too_large'
  /** 403: the right is missing. */
  | 'forbidden'
  /** 401: the session ended. */
  | 'unauthorized'
  /** No answer: offline, timed out, 5xx or 503. A create call may still have reached the tracker. */
  | 'lost';

export type FilingRefusal =
  | { readonly kind: PlainFilingRefusalKind }
  | { readonly kind: 'throttled'; readonly retryAfterSeconds: number | null }
  | { readonly kind: 'other'; readonly requestId: string | null };

export type FilingRefusalKind = FilingRefusal['kind'];

const VALIDATION_CODES: Readonly<Record<string, PlainFilingRefusalKind>> = {
  tracker_source_not_failed: 'not_failed',
  tracker_source_superseded: 'superseded',
  tracker_content_refused: 'content_refused',
};

const CONFLICT_CODES: Readonly<Record<string, PlainFilingRefusalKind>> = {
  tracker_write_disabled: 'write_disabled',
  tracker_reauth_required: 'reauth_required',
  tracker_target_missing: 'target_missing',
  tracker_provider_unavailable: 'provider_unavailable',
  tracker_preview_changed: 'preview_changed',
};

function plainKind(error: ApiError): PlainFilingRefusalKind | null {
  switch (error.kind) {
    case 'unauthenticated':
      return 'unauthorized';
    case 'csrf_failed':
    case 'forbidden':
      return 'forbidden';
    case 'not_found':
      return 'not_found';
    case 'conflict':
      return CONFLICT_CODES[error.code] ?? null;
    case 'validation':
      return VALIDATION_CODES[error.code] ?? null;
    case 'payload_too_large':
      return 'too_large';
    case 'unavailable':
    case 'network':
    case 'timeout':
      return 'lost';
    default:
      // A 500 carries no body the UI could word: the server may have acted before failing.
      return error.status >= 500 ? 'lost' : null;
  }
}

export function classifyFilingRefusal(error: ApiError): FilingRefusal {
  if (error.kind === 'rate_limited')
    return { kind: 'throttled', retryAfterSeconds: error.retryAfterSeconds };
  const kind = plainKind(error);
  return kind ? { kind } : { kind: 'other', requestId: error.requestId };
}

/** The classification of a caught value, or null when it is not an API refusal (an abort, a bug). */
export function filingRefusalOf(cause: unknown): FilingRefusal | null {
  return isApiRequestError(cause) ? classifyFilingRefusal(cause.error) : null;
}

/** The answers after which the session or the right is gone: nothing read may stay in memory. */
export function dropsFilingData(refusal: FilingRefusal): boolean {
  return refusal.kind === 'forbidden' || refusal.kind === 'unauthorized';
}
