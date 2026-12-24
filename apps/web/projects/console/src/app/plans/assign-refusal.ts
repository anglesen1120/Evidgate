// What a refused or unanswered plan assignment means. A stale read, an ended grant and an old
// sign-in change the screen instead and are handled by the store.

import type { ApiError } from '@web/core/http/api-error';

import { type PublishFailure, publishFailure } from '../settings/publish-failure';

function refusedMessage(error: ApiError): string | null {
  if (error.code === 'plan_usage_unreconciled') {
    return $localize`:@@console.plans.assign-unreconciled:This month's result counter is above what the ledger holds. Nothing changed: reconcile the counter before assigning a plan.`;
  }
  if (error.code === 'idempotency_conflict') {
    return $localize`:@@console.plans.assign-key-conflict:This request key was already used for another change. Nothing changed: read the assignment and try again.`;
  }
  if (error.kind === 'not_found') {
    return $localize`:@@console.plans.assign-unknown-revision:The chosen plan revision no longer exists. Nothing changed.`;
  }
  return error.kind === 'forbidden'
    ? $localize`:@@console.plans.assign-forbidden:This account may not assign plans. Nothing changed.`
    : null;
}

export function assignFailure(error: ApiError): PublishFailure {
  const failure = publishFailure(error);
  const message = refusedMessage(error);
  if (message !== null) return { ...failure, message, unconfirmed: false };
  return failure.unconfirmed
    ? {
        ...failure,
        message: $localize`:@@console.plans.assign-unconfirmed:The server did not confirm the assignment, so the plan may or may not have changed. Read the assignment before trying again.`,
      }
    : failure;
}
