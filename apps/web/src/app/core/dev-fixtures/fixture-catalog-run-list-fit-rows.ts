// Refusals of the run register and of the create request that the corpus has no file for. Each is
// the corpus 503 envelope with the members the status changes replaced; all text is synthetic.
// Reached only through an explicit `FixtureToggles` variant.

import runListUnavailable from '../../../../../../fixtures/web-api/run-list-unavailable/input.json';
import type { FixtureCatalogRow, FixtureDocument } from './fixture-document';

function refusal(
  operationId: 'listRuns' | 'createRun',
  variant: string,
  status: number,
  code: string,
  message: string,
  retryAfterSeconds?: number,
): FixtureDocument {
  const requestId = `018f0000-0000-7000-8000-000000000f${status.toString().slice(-2)}`;
  return {
    ...runListUnavailable,
    operation_id: operationId,
    variant,
    status,
    headers: {
      'X-Request-Id': requestId,
      ...(retryAfterSeconds === undefined ? {} : { 'Retry-After': `${retryAfterSeconds}` }),
    },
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

export const FIXTURE_CATALOG_RUN_LIST_FIT_ROWS: readonly FixtureCatalogRow[] = [
  {
    name: 'run-list-unauthenticated',
    derived: true,
    document: refusal(
      'listRuns',
      'unauthenticated',
      401,
      'unauthenticated',
      'the session is no longer valid',
    ),
  },
  {
    name: 'run-list-not-found',
    derived: true,
    document: refusal('listRuns', 'not-found', 404, 'not_found', 'no such project'),
  },
  {
    name: 'run-list-rate-limited',
    derived: true,
    document: refusal(
      'listRuns',
      'rate-limited',
      429,
      'rate_limited',
      'too many requests for the run list',
      30,
    ),
  },
  {
    name: 'run-create-rate-limited',
    derived: true,
    document: refusal(
      'createRun',
      'rate-limited',
      429,
      'rate_limited',
      'too many run requests for this project',
      30,
    ),
  },
];
