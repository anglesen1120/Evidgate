// Evidence-region states the corpus has no file for: refusals of the revision list, a two-page
// keyset walk and its refused continuation, and one revision naming every missing-evidence code.
// Every row is derived from the corpus revision page or uses its error envelope; all text is
// synthetic. Reached only through an explicit `FixtureToggles` variant.

import runDetail from '../../../../../../fixtures/web-api/run-detail/input.json';
import runEvidenceRevisions from '../../../../../../fixtures/web-api/run-evidence-revisions/input.json';
import type { FixtureCatalogRow, FixtureDocument } from './fixture-document';

/** The cursor the two-page walk serves; only these rows declare it. */
const OLDER_CURSOR = 'evidence-page-older';
const REFUSED_CURSOR = 'evidence-page-refused';

const EVERY_MISSING_CODE = [
  'missing_shard',
  'count_mismatch',
  'artifact_missing',
  'build_mismatch',
  'unknown_status',
  'setup_error',
  'stale_epoch',
  'missing_result',
];

const [newest, middle, oldest] = runEvidenceRevisions.body.items;

function page(variant: string, items: unknown[], nextCursor: string | null): FixtureDocument {
  return {
    ...runEvidenceRevisions,
    variant,
    body: { items, next_cursor: nextCursor },
  };
}

function refusal(
  variant: string,
  status: number,
  code: string,
  message: string,
  retryAfterSeconds?: number,
): FixtureDocument {
  const requestId = `018f0000-0000-7000-8000-000000000e${status}`;
  return {
    operation_id: 'listEvidenceRevisions',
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

/** A canceled run whose second shard kept sending after the cancel: informational counts only. */
const lateEvents: FixtureDocument = {
  ...runDetail,
  variant: 'detail-late-events',
  body: {
    ...runDetail.body,
    state: 'canceled',
    after_cancel_events: 3,
    producers: runDetail.body.producers.map((slot, index) =>
      index === 1 ? { ...slot, after_cancel_events: 3, stale_epoch_events: 1 } : slot,
    ),
  },
};

/** Producer ids at a length a real shard naming scheme reaches, with one silent slot. */
const LONG_PRODUCERS = [
  `shard-${'integration-checkout-payments-'.repeat(3)}1`,
  `shard-${'integration-checkout-payments-'.repeat(3)}2`,
];
const longProducers: FixtureDocument = {
  ...runDetail,
  variant: 'detail-long-producers',
  body: {
    ...runDetail.body,
    declared_producers: LONG_PRODUCERS,
    producers: runDetail.body.producers.slice(0, 1).map((slot) => ({
      ...slot,
      producer_id: LONG_PRODUCERS[0],
      count: 1_234_567,
      expected: 1_234_569,
      last_sequence: 9_876_543,
    })),
  },
};

export const FIXTURE_CATALOG_EVIDENCE_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'run-detail-late-events', derived: true, document: lateEvents },
  { name: 'run-detail-long-producers', derived: true, document: longProducers },
  {
    name: 'run-evidence-revisions-forbidden',
    derived: true,
    document: refusal('forbidden', 403, 'forbidden', 'the run evidence is not permitted'),
  },
  {
    name: 'run-evidence-revisions-not-found',
    derived: true,
    document: refusal('not-found', 404, 'not_found', 'the run evidence is not available'),
  },
  {
    name: 'run-evidence-revisions-rate-limited',
    derived: true,
    document: refusal('rate-limited', 429, 'rate_limited', 'too many evidence requests', 30),
  },
  {
    name: 'run-evidence-revisions-all-reasons',
    derived: true,
    document: page(
      'all-reasons',
      [{ ...middle, revision_no: 4, missing: EVERY_MISSING_CODE }, newest],
      null,
    ),
  },
  {
    name: 'run-evidence-revisions-paged',
    derived: true,
    document: page('paged', [newest, middle], OLDER_CURSOR),
  },
  {
    name: 'run-evidence-revisions-paged-older',
    derived: true,
    cursor: OLDER_CURSOR,
    document: page('paged-older', [oldest], null),
  },
  {
    name: 'run-evidence-revisions-paged-refused',
    derived: true,
    document: page('paged-refused', [newest, middle], REFUSED_CURSOR),
  },
  {
    // Slower than the run read beside it, so the panel's own loading state is on screen.
    name: 'run-evidence-revisions-slow',
    derived: true,
    document: { ...page('slow', [newest, middle, oldest], null), latency_ms: 4000 },
  },
  {
    name: 'run-evidence-revisions-refused-older',
    derived: true,
    cursor: REFUSED_CURSOR,
    document: refusal('refused-older', 429, 'rate_limited', 'too many evidence requests', 30),
  },
];
