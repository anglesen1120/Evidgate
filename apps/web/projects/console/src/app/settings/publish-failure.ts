// What a refused or unanswered publish means for the operator. A refused revision (412) and a refused
// account (403) change the screen instead and are handled by the store.

import type { ApiError } from '@web/core/http/api-error';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import type { SettingsGroup } from './settings-group';

export interface PublishFailure {
  /** Form-level text; `null` when the named fields say it. */
  readonly message: string | null;
  readonly requestId: string | null;
  readonly fields: readonly string[];
  /** The server may or may not have saved: a read is offered, never a resend. */
  readonly unconfirmed: boolean;
  /** Only a new sign-in issues a new request token, so publishing again cannot help. */
  readonly signInAgain: boolean;
}

export function publishFailure(error: ApiError, group: SettingsGroup): PublishFailure {
  const fields = group.fields
    .filter((field) => error.details.some((detail) => detail.path === `/fields/${field.name}`))
    .map((field) => field.name);
  const requestId = error.requestId === null ? null : escapeFormatChars(error.requestId);
  const failure = { requestId, fields, unconfirmed: false, signInAgain: false };
  if (error.status === 428) {
    return {
      ...failure,
      message: $localize`:@@console.publish.precondition-required:The server did not receive the revision to publish over, which is a fault in this console. Nothing was saved.`,
    };
  }
  if (error.kind === 'csrf_failed') {
    return {
      ...failure,
      signInAgain: true,
      message: $localize`:@@console.publish.csrf:The request could not be verified and nothing was saved. Publishing again will not help: sign in again.`,
    };
  }
  if (error.kind === 'rate_limited') return { ...failure, message: waitMessage(error) };
  if (error.status === 503) {
    return {
      ...failure,
      message: $localize`:@@console.error.unavailable:The operator service is not available right now. Nothing was changed. Try again shortly.`,
    };
  }
  if (fields.length > 0) return { ...failure, message: null };
  if (error.kind === 'validation' || (error.status >= 400 && error.status < 500)) {
    return {
      ...failure,
      message: $localize`:@@console.publish.refused-values:The server did not accept these values. Nothing was saved.`,
    };
  }
  return {
    ...failure,
    unconfirmed: true,
    message: $localize`:@@console.publish.unconfirmed:The server did not confirm the publish, so it may or may not have been saved. Read the current values before publishing again.`,
  };
}

function waitMessage(error: ApiError): string {
  const seconds = error.retryAfterSeconds;
  return seconds === null
    ? $localize`:@@console.publish.rate-limited:Too many requests. Nothing was saved. Try again shortly.`
    : $localize`:@@console.publish.rate-limited-wait:Too many requests. Nothing was saved. Wait ${seconds}:seconds: seconds, then try again.`;
}
