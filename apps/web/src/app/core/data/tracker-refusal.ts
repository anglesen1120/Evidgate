// The refusals the tracker page tells apart. `ApiError.kind` already separates status classes; the
// tracker routes add three 409 codes and two 422 reasons the page needs its own sentence for.
import { ApiRequestError, type ApiError } from '../http/api-error';

export type TrackerRefusalKind =
  /** 401: the session ended; sign in again. */
  | 'session_expired'
  /** 403: the caller lacks `project:write` (or the project scope). */
  | 'forbidden'
  /** 404: unknown, other project's, other tenant's or disconnected connection. */
  | 'not_found'
  /** 409 `tracker_provider_unavailable`: this deployment has no OAuth client for the tracker. */
  | 'provider_unavailable'
  /** 409 `tracker_connection_exists`: the project already has a live connection to it. */
  | 'connection_exists'
  /** 409 `tracker_reauth_required`: the stored grant is unusable; reconnect. */
  | 'reauth_required'
  /** 422 reason `selection_required`: nothing was imported yet, so there is nothing to sync. */
  | 'selection_required'
  /** 422 reason `not_offered`: the site or team is not one the connection may read. */
  | 'not_offered'
  /** Any other 422: the filter or cursor was refused. */
  | 'invalid_filter'
  /** 413: the filter body was too large. */
  | 'too_large'
  /** 503: the provider or a lock was busy; `retryAfterSeconds` may be set. */
  | 'unavailable'
  /** 429: `retryAfterSeconds` is the server's `Retry-After`. */
  | 'throttled'
  /** No HTTP answer: offline or timed out. */
  | 'network'
  | 'other';

export interface TrackerRefusal {
  readonly kind: TrackerRefusalKind;
  readonly retryAfterSeconds: number | null;
}

const CONFLICT_CODES: Readonly<Record<string, TrackerRefusalKind>> = {
  tracker_provider_unavailable: 'provider_unavailable',
  tracker_connection_exists: 'connection_exists',
  tracker_reauth_required: 'reauth_required',
};

function validationKind(error: ApiError): TrackerRefusalKind {
  const reasons = error.details.map((detail) => detail.reason);
  if (reasons.includes('selection_required')) return 'selection_required';
  if (reasons.includes('not_offered')) return 'not_offered';
  return 'invalid_filter';
}

function kindOf(error: ApiError): TrackerRefusalKind {
  switch (error.kind) {
    case 'unauthenticated':
      return 'session_expired';
    case 'csrf_failed':
    case 'forbidden':
      return 'forbidden';
    case 'not_found':
      return 'not_found';
    case 'conflict':
      return CONFLICT_CODES[error.code] ?? 'other';
    case 'validation':
      return validationKind(error);
    case 'payload_too_large':
      return 'too_large';
    case 'rate_limited':
      return 'throttled';
    case 'unavailable':
      return 'unavailable';
    case 'network':
    case 'timeout':
      return 'network';
    default:
      return 'other';
  }
}

export function classifyTrackerRefusal(error: ApiError): TrackerRefusal {
  return { kind: kindOf(error), retryAfterSeconds: error.retryAfterSeconds };
}

/** A tracker call refused by the server, with the page-level classification already attached. */
export class TrackerRequestError extends ApiRequestError {
  readonly refusal: TrackerRefusal;

  constructor(error: ApiError, options?: ErrorOptions) {
    super(error, options);
    this.name = 'TrackerRequestError';
    this.refusal = classifyTrackerRefusal(error);
  }
}

/** The classification of a caught value, or null when it is not an API refusal (an abort, a bug). */
export function trackerRefusalOf(value: unknown): TrackerRefusal | null {
  if (value instanceof TrackerRequestError) return value.refusal;
  return value instanceof ApiRequestError ? classifyTrackerRefusal(value.error) : null;
}
