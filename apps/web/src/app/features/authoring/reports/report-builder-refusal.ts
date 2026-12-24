import type { ApiError } from '../../../core/http/api-error';
import { BUILDER_FIELDS, type BuilderField, type BuilderScope } from './report-builder.model';
import { REPORT_BUILDER_COPY as copy, requestIdLine } from './report-builder.copy';

export type FieldErrors = Readonly<Partial<Record<BuilderField, string>>>;

export interface SubmitRefusal {
  readonly fields: FieldErrors;
  /** Set when the refusal belongs to the form as a whole. */
  readonly failure: ApiError | null;
  /** The selection is no longer what the screen shows: the list or the release is read again. */
  readonly reloadSelection: boolean;
}

const KNOWN_REASONS: Readonly<Record<string, string>> = {
  unsupported_scope: copy.unsupportedScope,
  unsupported_section: copy.unsupportedSection,
  unknown_selection: copy.unknownSelection,
  too_long: copy.tooLong,
};

/** What the server's refusals of `selected_ids` mean when the selection is one release. */
const RELEASE_REASONS: Readonly<Record<string, string>> = {
  unknown_selection: copy.unknownRelease,
  release_not_active: copy.releaseNotActive,
  out_of_range: copy.oneRelease,
};

/** `/sections/0` and `sections` both name the `sections` control. */
function fieldOf(path: string | null | undefined): BuilderField | undefined {
  const [head] = (path ?? '').replace(/^\//, '').split(/[/[.]/);
  return BUILDER_FIELDS.find((field) => field === head);
}

export function refusalOf(error: ApiError, scope: BuilderScope | null): SubmitRefusal {
  const fields: Partial<Record<BuilderField, string>> = {};
  let reloadSelection = false;
  if (error.kind === 'validation') {
    for (const detail of error.details) {
      const field = fieldOf(detail.path);
      if (!field) continue;
      const reason = detail.reason ?? '';
      const own =
        scope === 'release' && field === 'selected_ids' ? RELEASE_REASONS[reason] : undefined;
      fields[field] ??= own ?? KNOWN_REASONS[reason] ?? copy.refusedValue;
      reloadSelection ||= reason === 'unknown_selection' || reason === 'release_not_active';
    }
  }
  const failure = Object.keys(fields).length > 0 ? null : error;
  return { fields, failure, reloadSelection };
}

/** A 413, or the 422 for a request the report queue cannot take. */
const isTooLarge = (error: ApiError): boolean =>
  error.kind === 'payload_too_large' ||
  (error.kind === 'validation' &&
    error.details.some((detail) => detail.path === '/' && detail.reason === 'too_large'));

/** The sentence under the form-level failure title; retry waits are drawn by the retry panel. */
export function failureMessage(error: ApiError): string {
  if (isTooLarge(error)) return copy.requestTooLarge;
  switch (error.kind) {
    case 'idempotency_conflict':
      return copy.keyConflict;
    case 'csrf_failed':
      return copy.csrf;
    case 'network':
    case 'timeout':
      return copy.unreachable;
    default:
      return error.requestId ? `${copy.failed} ${requestIdLine(error.requestId)}` : copy.failed;
  }
}

/** The retry button's words for a failure; `null` when pressing again cannot help. */
export function failureAction(error: ApiError): string | null {
  if (error.kind === 'payload_too_large' || error.kind === 'validation') return null;
  return error.kind === 'idempotency_conflict' ? copy.submitAgain : copy.tryAgain;
}
