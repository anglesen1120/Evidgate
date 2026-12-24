// Where a refused publish belongs: under the field the server named, or in a banner.

import type { ApiError } from '@web/core/http/api-error';

import { type PublishFailure, publishFailure } from '../settings/publish-failure';

export interface Refused {
  readonly code?: string;
  readonly label?: string;
  readonly limits?: string;
}

/** `null`: the server named no field of this form. */
export function refusedField(error: ApiError): Refused | null {
  if (error.status !== 422) return null;
  if (error.code === 'invalid_plan_code') {
    return {
      code: $localize`:@@console.plans.refused-code:The server refused this plan code. Nothing was saved.`,
    };
  }
  const paths = error.details.map((detail) => detail.path ?? '');
  if (paths.includes('/label')) {
    return {
      label: $localize`:@@console.plans.refused-label:The server refused this name. Nothing was saved.`,
    };
  }
  return paths.some((path) => path === '/limits' || path.startsWith('/limits/'))
    ? {
        limits: $localize`:@@console.plans.refused-limits:The server refused the monthly limits and did not say which one. Nothing was saved.`,
      }
    : null;
}

export function planFailure(error: ApiError): PublishFailure {
  const failure = publishFailure(error);
  if (error.kind === 'forbidden') {
    return {
      ...failure,
      message: $localize`:@@console.plans.publish-forbidden:This account may not publish plans. Nothing was saved.`,
    };
  }
  return failure;
}
