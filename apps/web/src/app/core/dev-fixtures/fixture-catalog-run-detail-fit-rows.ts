// Run-detail states the corpus has no file for: a failed, limited or signed-out run read, an
// incomplete run, long identity strings and every refusal of the cancel command. Every row is
// derived from the ready run or uses the error envelope; all text is synthetic. Reached only
// through an explicit `FixtureToggles` variant.

import runDetail from '../../../../../../fixtures/web-api/run-detail/input.json';
import type { FixtureCatalogRow, FixtureDocument } from './fixture-document';

function refusal(
  operationId: 'getRun' | 'cancelRun',
  variant: string,
  status: number,
  code: string,
  message: string,
  retryAfterSeconds?: number,
): FixtureDocument {
  const requestId = `018f0000-0000-7000-8000-00000000f${status}`;
  return {
    operation_id: operationId,
    variant,
    status,
    headers: {
      'X-Request-Id': requestId,
      ...(retryAfterSeconds === undefined ? {} : { 'Retry-After': `${retryAfterSeconds}` }),
    },
    latency_ms: 0,
    body: {
      error: {
        code,
        message,
        request_id: requestId,
        retryable: retryAfterSeconds !== undefined,
        details: [],
      },
    },
  };
}

const incomplete: FixtureDocument = {
  ...runDetail,
  variant: 'detail-incomplete',
  body: { ...runDetail.body, state: 'incomplete', completeness: 'incomplete' },
};

/** A branch and environment at the length real naming schemes reach, on a cancellable run. */
const longStrings: FixtureDocument = {
  ...runDetail,
  variant: 'detail-long-strings',
  body: {
    ...runDetail.body,
    state: 'collecting',
    ref: {
      ...runDetail.body.ref,
      name: `feature/${'checkout-order-confirmation-'.repeat(5)}candidate`,
      pr_number: 1_234_567,
    },
    environment: {
      ...runDetail.body.environment,
      environment_key: `staging-${'vietnam-southeast-'.repeat(3)}ci`,
    },
  },
};

export const FIXTURE_CATALOG_RUN_DETAIL_FIT_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'run-detail-incomplete', derived: true, document: incomplete },
  { name: 'run-detail-long-strings', derived: true, document: longStrings },
  {
    name: 'run-detail-unavailable',
    derived: true,
    document: refusal(
      'getRun',
      'detail-unavailable',
      503,
      'unavailable',
      'the run service is unavailable for this request',
      5,
    ),
  },
  {
    name: 'run-detail-rate-limited',
    derived: true,
    document: refusal(
      'getRun',
      'detail-rate-limited',
      429,
      'rate_limited',
      'too many run requests',
      30,
    ),
  },
  {
    name: 'run-detail-unauthenticated',
    derived: true,
    document: refusal(
      'getRun',
      'detail-unauthenticated',
      401,
      'unauthenticated',
      'the session is no longer valid',
    ),
  },
  {
    name: 'run-cancel-forbidden',
    derived: true,
    document: refusal(
      'cancelRun',
      'forbidden',
      403,
      'forbidden',
      'cancelling this run is not permitted',
    ),
  },
  {
    name: 'run-cancel-conflict',
    derived: true,
    document: refusal(
      'cancelRun',
      'conflict',
      409,
      'invalid_transition',
      'the run cannot be cancelled from its current state',
    ),
  },
  {
    name: 'run-cancel-rate-limited',
    derived: true,
    document: refusal(
      'cancelRun',
      'rate-limited',
      429,
      'rate_limited',
      'too many cancel requests',
      30,
    ),
  },
];
