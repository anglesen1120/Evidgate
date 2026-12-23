import type { ApiError } from '../../core/http/api-error';
import { codePoints } from './editor/editor.model';

/** The bound of a reason a person writes on a save, a restore or an apply. */
export const REASON_LIMIT = 500;

/** The server trims before it measures, so the web counts the same text. */
export function reasonLength(value: string): number {
  return codePoints(value.trim(), REASON_LIMIT);
}

/** A blank reason is left out of the request: an omitted one keeps the server behaviour as it was. */
export function optionalReason(value: string): { readonly reason?: string } {
  return value.trim() ? { reason: value } : {};
}

/** What the field must say before anything is sent. */
export function reasonProblem(value: string, required: boolean): string | null {
  if (required && !value.trim())
    return $localize`:@@authoring.reason.required:Enter a reason before continuing.`;
  return reasonLength(value) > REASON_LIMIT
    ? $localize`:@@authoring.reason.too-long:Use no more than 500 characters for the reason.`
    : null;
}

/** The server's refusal of the reason it was sent, as a sentence for the field; null for any other. */
export function reasonRefusal(error: ApiError | null | undefined): string | null {
  const detail = error?.details.find((entry) => entry.path === '/reason');
  if (!detail) return null;
  switch (detail.reason) {
    case 'secret_value_detected':
      return $localize`:@@authoring.reason.secret:The reason looks like it holds a password, key or token. Remove it and try again.`;
    case 'too_long':
      return $localize`:@@authoring.reason.too-long:Use no more than 500 characters for the reason.`;
    case 'required':
      return $localize`:@@authoring.reason.required:Enter a reason before continuing.`;
    default:
      return $localize`:@@authoring.reason.refused:The server refused this reason. Review it before trying again.`;
  }
}
