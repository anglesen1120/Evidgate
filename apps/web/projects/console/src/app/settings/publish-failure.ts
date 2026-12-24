// What a refused or unanswered publish means for the operator. A refused revision (412), a refused
// account (403) and a sign-in that is too old change the screen instead and are handled by the store.

import type { ApiError } from '@web/core/http/api-error';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import type { SettingsGroup } from './settings-group';

export interface PublishFailure {
  readonly heading?: string;
  /** Form-level text; `null` when the named fields say it. */
  readonly message: string | null;
  readonly requestId: string | null;
  /** The server's reason per refused pointer, such as `/fields/client_id` or `/secrets/client_secret`. */
  readonly reasons: Readonly<Record<string, string>>;
  /** The server may or may not have saved: a read is offered, never a resend. */
  readonly unconfirmed: boolean;
  /** Only a new sign-in issues a new request token, so publishing again cannot help. */
  readonly signInAgain: boolean;
}

function refusedPointers(error: ApiError, group?: SettingsGroup): Record<string, string> {
  const known = [
    ...(group?.fields ?? []).map((field) => `/fields/${field.name}`),
    ...(group?.secrets ?? []).map((secret) => `/secrets/${secret.name}`),
  ];
  return Object.fromEntries(
    error.details
      .filter((detail) => known.includes(detail.path ?? ''))
      .map((detail) => [detail.path ?? '', detail.reason ?? '']),
  );
}

/** `group` names the pointers a refusal may be pinned on; a command without a form has none. */
export function publishFailure(error: ApiError, group?: SettingsGroup): PublishFailure {
  const reasons = refusedPointers(error, group);
  const requestId = error.requestId === null ? null : escapeFormatChars(error.requestId);
  const failure = { requestId, reasons, unconfirmed: false, signInAgain: false };
  if (error.code === 'billing_write_required') {
    return {
      ...failure,
      heading: $localize`:@@console.publish.billing-title:You may not change the spend cap`,
      message: $localize`:@@console.publish.billing:Raising the cap needs the billing:write permission. Nothing was changed.`,
    };
  }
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
  if (error.code === 'secret_unavailable') {
    return {
      ...failure,
      message: $localize`:@@console.publish.secret-unavailable:The server could not keep the new secret, so nothing was saved. Type it again and publish.`,
    };
  }
  if (error.kind === 'rate_limited') return { ...failure, message: waitMessage(error) };
  if (error.status === 503) {
    return {
      ...failure,
      message: $localize`:@@console.error.unavailable:The operator service is not available right now. Nothing was changed. Try again shortly.`,
    };
  }
  if (Object.keys(reasons).length > 0) return { ...failure, message: null };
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

/** A change that waits for a recent sign-in was not sent, because the session could not be read. */
export function sessionUnchecked(error: ApiError): PublishFailure {
  return {
    message: $localize`:@@console.publish.session-unchecked:Your session could not be checked, so nothing was sent. Try again shortly.`,
    requestId: error.requestId === null ? null : escapeFormatChars(error.requestId),
    reasons: {},
    unconfirmed: false,
    signInAgain: false,
  };
}

/** The text under a secret field for a refusal the server pinned on it. */
export function secretRefusalText(reason: string): string {
  switch (reason) {
    case 'not_verified':
      return $localize`:@@console.secret.not-verified:The provider gave no clear answer, so nothing was changed. The working one is still in use. Type it again to retry.`;
    case 'validation_timeout':
      return $localize`:@@console.secret.timeout:The provider did not answer in time. Nothing was changed; the working one is still in use. Type it again to retry.`;
    case 'required':
      return $localize`:@@console.secret.required:Type the secret. It is needed for this change.`;
    default:
      return $localize`:@@console.secret.rejected:The server could not validate this value. The working one is still in use. Type it again.`;
  }
}

function waitMessage(error: ApiError): string {
  const seconds = error.retryAfterSeconds;
  // No usable pause reads like none at all.
  return seconds === null || !Number.isFinite(seconds) || seconds <= 0
    ? $localize`:@@console.publish.rate-limited:Too many requests. Nothing was saved. Try again shortly.`
    : $localize`:@@console.publish.rate-limited-wait:Too many requests. Nothing was saved. Wait ${seconds}:seconds: seconds, then try again.`;
}
