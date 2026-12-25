import list from '../../../../../../fixtures/web-api/case-import-mappings-list/input.json';
import empty from '../../../../../../fixtures/web-api/case-import-mappings-empty/input.json';
import longNames from '../../../../../../fixtures/web-api/case-import-mappings-long-names/input.json';
import forbidden from '../../../../../../fixtures/web-api/case-import-mappings-forbidden/input.json';
import notFound from '../../../../../../fixtures/web-api/case-import-mappings-not-found/input.json';
import rateLimited from '../../../../../../fixtures/web-api/case-import-mappings-rate-limited/input.json';
import unavailable from '../../../../../../fixtures/web-api/case-import-mappings-unavailable/input.json';
import resolved from '../../../../../../fixtures/web-api/case-import-mapping-resolved/input.json';
import conflict from '../../../../../../fixtures/web-api/case-import-mapping-conflict/input.json';
import caseNotFound from '../../../../../../fixtures/web-api/case-import-mapping-case-not-found/input.json';
import gone from '../../../../../../fixtures/web-api/case-import-mapping-gone/input.json';
import denied from '../../../../../../fixtures/web-api/case-import-mapping-denied/input.json';
import throttled from '../../../../../../fixtures/web-api/case-import-mapping-rate-limited/input.json';
import outage from '../../../../../../fixtures/web-api/case-import-mapping-unavailable/input.json';
import caseDetailOutage from '../../../../../../fixtures/web-api/catalog-case-detail-unavailable/input.json';
import caseDetail from '../../../../../../fixtures/web-api/catalog-case-detail/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_CASE_MAPPING_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'case-import-mappings-list', document: list },
  { name: 'case-import-mappings-empty', document: empty },
  { name: 'case-import-mappings-long-names', document: longNames },
  { name: 'case-import-mappings-forbidden', document: forbidden },
  { name: 'case-import-mappings-not-found', document: notFound },
  { name: 'case-import-mappings-rate-limited', document: rateLimited },
  { name: 'case-import-mappings-unavailable', document: unavailable },
  { name: 'case-import-mapping-resolved', document: resolved },
  { name: 'case-import-mapping-conflict', document: conflict },
  { name: 'case-import-mapping-case-not-found', document: caseNotFound },
  { name: 'case-import-mapping-gone', document: gone },
  { name: 'case-import-mapping-denied', document: denied },
  { name: 'case-import-mapping-rate-limited', document: throttled },
  { name: 'case-import-mapping-unavailable', document: outage },
  { name: 'catalog-case-detail', document: caseDetail },
  { name: 'catalog-case-detail-unavailable', document: caseDetailOutage },
];
