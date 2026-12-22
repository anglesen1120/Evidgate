// The requirement workspace's corpus rows: every refusal the endpoints document. The states a
// static document cannot carry (the stored head, history and links a review edits) live in the
// scenarios `fixture-requirements.ts` and `fixture-requirement-coverage.ts`.
import d1 from '../../../../../../fixtures/web-api/requirement-list-forbidden/input.json';
import d2 from '../../../../../../fixtures/web-api/requirement-list-not-found/input.json';
import d3 from '../../../../../../fixtures/web-api/requirement-list-error/input.json';
import d4 from '../../../../../../fixtures/web-api/requirement-get-forbidden/input.json';
import d5 from '../../../../../../fixtures/web-api/requirement-get-not-found/input.json';
import d6 from '../../../../../../fixtures/web-api/requirement-get-error/input.json';
import d7 from '../../../../../../fixtures/web-api/requirement-versions-forbidden/input.json';
import d8 from '../../../../../../fixtures/web-api/requirement-versions-not-found/input.json';
import d9 from '../../../../../../fixtures/web-api/requirement-versions-error/input.json';
import d10 from '../../../../../../fixtures/web-api/requirement-coverage-forbidden/input.json';
import d11 from '../../../../../../fixtures/web-api/requirement-coverage-not-found/input.json';
import d12 from '../../../../../../fixtures/web-api/requirement-coverage-error/input.json';
import d13 from '../../../../../../fixtures/web-api/requirement-create-validation-title/input.json';
import d14 from '../../../../../../fixtures/web-api/requirement-create-validation-ref/input.json';
import d15 from '../../../../../../fixtures/web-api/requirement-create-parent-cycle/input.json';
import d16 from '../../../../../../fixtures/web-api/requirement-create-body-too-large/input.json';
import d17 from '../../../../../../fixtures/web-api/requirement-create-retry-after/input.json';
import d18 from '../../../../../../fixtures/web-api/requirement-create-forbidden/input.json';
import d19 from '../../../../../../fixtures/web-api/requirement-update-validation-title/input.json';
import d20 from '../../../../../../fixtures/web-api/requirement-update-validation-ref/input.json';
import d21 from '../../../../../../fixtures/web-api/requirement-update-parent-cycle/input.json';
import d22 from '../../../../../../fixtures/web-api/requirement-update-body-too-large/input.json';
import d23 from '../../../../../../fixtures/web-api/requirement-update-retry-after/input.json';
import d24 from '../../../../../../fixtures/web-api/requirement-update-forbidden/input.json';
import d25 from '../../../../../../fixtures/web-api/requirement-update-not-found/input.json';
import d26 from '../../../../../../fixtures/web-api/requirement-update-precondition-failed/input.json';
import d27 from '../../../../../../fixtures/web-api/requirement-delete-precondition-failed/input.json';
import d28 from '../../../../../../fixtures/web-api/requirement-delete-not-found/input.json';
import d29 from '../../../../../../fixtures/web-api/requirement-restore-restore-reason-required/input.json';
import d30 from '../../../../../../fixtures/web-api/requirement-restore-restore-412/input.json';
import d31 from '../../../../../../fixtures/web-api/requirement-restore-not-found/input.json';
import d32 from '../../../../../../fixtures/web-api/requirement-link-create-old-pin-409/input.json';
import d33 from '../../../../../../fixtures/web-api/requirement-link-create-head-moved-412/input.json';
import d34 from '../../../../../../fixtures/web-api/requirement-link-create-target-invalid/input.json';
import d35 from '../../../../../../fixtures/web-api/requirement-link-create-not-found/input.json';
import d36 from '../../../../../../fixtures/web-api/requirement-link-delete-unlink-not-found/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_REQUIREMENT_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'requirement-list-forbidden', document: d1 },
  { name: 'requirement-list-not-found', document: d2 },
  { name: 'requirement-list-error', document: d3 },
  { name: 'requirement-get-forbidden', document: d4 },
  { name: 'requirement-get-not-found', document: d5 },
  { name: 'requirement-get-error', document: d6 },
  { name: 'requirement-versions-forbidden', document: d7 },
  { name: 'requirement-versions-not-found', document: d8 },
  { name: 'requirement-versions-error', document: d9 },
  { name: 'requirement-coverage-forbidden', document: d10 },
  { name: 'requirement-coverage-not-found', document: d11 },
  { name: 'requirement-coverage-error', document: d12 },
  { name: 'requirement-create-validation-title', document: d13 },
  { name: 'requirement-create-validation-ref', document: d14 },
  { name: 'requirement-create-parent-cycle', document: d15 },
  { name: 'requirement-create-body-too-large', document: d16 },
  { name: 'requirement-create-retry-after', document: d17 },
  { name: 'requirement-create-forbidden', document: d18 },
  { name: 'requirement-update-validation-title', document: d19 },
  { name: 'requirement-update-validation-ref', document: d20 },
  { name: 'requirement-update-parent-cycle', document: d21 },
  { name: 'requirement-update-body-too-large', document: d22 },
  { name: 'requirement-update-retry-after', document: d23 },
  { name: 'requirement-update-forbidden', document: d24 },
  { name: 'requirement-update-not-found', document: d25 },
  { name: 'requirement-update-precondition-failed', document: d26 },
  { name: 'requirement-delete-precondition-failed', document: d27 },
  { name: 'requirement-delete-not-found', document: d28 },
  { name: 'requirement-restore-restore-reason-required', document: d29 },
  { name: 'requirement-restore-restore-412', document: d30 },
  { name: 'requirement-restore-not-found', document: d31 },
  { name: 'requirement-link-create-old-pin-409', document: d32 },
  { name: 'requirement-link-create-head-moved-412', document: d33 },
  { name: 'requirement-link-create-target-invalid', document: d34 },
  { name: 'requirement-link-create-not-found', document: d35 },
  { name: 'requirement-link-delete-unlink-not-found', document: d36 },
];
