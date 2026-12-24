// What a refused or unanswered access request means for the operator, and where to say it.

import type { ApiError } from '@web/core/http/api-error';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { TOO_LONG } from './request-draft';

export type RequestField = 'org' | 'scopes' | 'projects' | 'reason' | 'expires';

export interface RequestProblem {
  /** `null` when the marked fields say it all. */
  readonly message: string | null;
  readonly requestId: string | null;
  readonly fields: Readonly<Partial<Record<RequestField, string>>>;
  readonly signInAgain: boolean;
}

const POINTERS: Readonly<Record<string, readonly [RequestField, () => string]>> = {
  '/org_id': [
    'org',
    () =>
      $localize`:@@console.tenants.refused-org:The server did not accept this organization id. Nothing was filed.`,
  ],
  '/project_ids': [
    'projects',
    () =>
      $localize`:@@console.tenants.refused-projects:The server did not accept these project ids. Nothing was filed.`,
  ],
  '/reason': [
    'reason',
    () =>
      $localize`:@@console.tenants.refused-reason:The server did not accept this reason. Nothing was filed.`,
  ],
  '/expires_at': [
    'expires',
    () =>
      $localize`:@@console.tenants.refused-expires:The server did not accept this end time. Nothing was filed.`,
  ],
};

function fieldOf(error: ApiError): [RequestField, string] | null {
  switch (error.code) {
    case 'secret_value_detected':
      return [
        'reason',
        $localize`:@@console.tenants.secret:The reason looks like a credential. Remove it and send the request again. Nothing was saved.`,
      ];
    case 'grant_window_too_long':
      return ['expires', TOO_LONG];
    case 'grant_window_invalid':
      return [
        'expires',
        $localize`:@@console.tenants.refused-expires:The server did not accept this end time. Nothing was filed.`,
      ];
    case 'scope_not_allowed':
      return [
        'scopes',
        $localize`:@@console.tenants.refused-scope:The server does not allow one of these scopes. Nothing was filed.`,
      ];
    default:
      return null;
  }
}

const unconfirmedMessage = (): string =>
  $localize`:@@console.tenants.unconfirmed:The server did not confirm the request, so it may or may not have been filed. Press File request again without changing it: the same request is not filed twice.`;

function formMessage(error: ApiError): string {
  if (error.code === 'too_many_open_requests') {
    return $localize`:@@console.tenants.too-many:There are too many open requests already. Withdraw one under My requests, then file again. Nothing was filed.`;
  }
  switch (error.kind) {
    case 'idempotency_conflict':
      return $localize`:@@console.tenants.key-used:This attempt was already used for a different request, so nothing new was filed. Look at My requests, then file again.`;
    case 'not_found':
      return $localize`:@@console.tenants.no-such:No such organization or project was found. Nothing was filed.`;
    case 'csrf_failed':
      return $localize`:@@console.tenants.csrf:The request could not be verified and nothing was filed. Sign in again.`;
    case 'rate_limited':
      return $localize`:@@console.tenants.limited:Too many requests. Nothing was filed. Try again shortly.`;
  }
  return error.status >= 400 && error.status < 500
    ? $localize`:@@console.tenants.refused:The server did not accept the request. Nothing was filed.`
    : unconfirmedMessage();
}

/** `unconfirmed`: the answer does not say whether the request is filed. */
export function requestProblem(error: ApiError, unconfirmed: boolean): RequestProblem {
  const fields: Partial<Record<RequestField, string>> = {};
  const pinned = unconfirmed ? null : fieldOf(error);
  if (pinned) fields[pinned[0]] = pinned[1];
  else if (!unconfirmed) {
    for (const detail of error.details) {
      const known = POINTERS[detail.path ?? ''];
      if (known) fields[known[0]] = known[1]();
    }
  }
  return {
    message:
      Object.keys(fields).length > 0
        ? null
        : unconfirmed
          ? unconfirmedMessage()
          : formMessage(error),
    requestId: error.requestId === null ? null : escapeFormatChars(error.requestId),
    fields,
    signInAgain: error.kind === 'csrf_failed',
  };
}
