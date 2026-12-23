// Catalog samples for the five test-report operations, registered like the requirement rows.
import d1 from '../../../../../../fixtures/web-api/report-list-ok/input.json';
import d2 from '../../../../../../fixtures/web-api/report-create-ok/input.json';
import d3 from '../../../../../../fixtures/web-api/report-job-ok/input.json';
import d4 from '../../../../../../fixtures/web-api/report-detail-ok/input.json';
import d5 from '../../../../../../fixtures/web-api/report-download-ok/input.json';
import d6 from '../../../../../../fixtures/web-api/report-share-create-ok/input.json';
import d7 from '../../../../../../fixtures/web-api/report-share-list-ok/input.json';
import d8 from '../../../../../../fixtures/web-api/report-share-revoke-ok/input.json';
import d9 from '../../../../../../fixtures/web-api/report-share-read-ok/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_REPORT_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'report-list-ok', document: d1 },
  { name: 'report-create-ok', document: d2 },
  { name: 'report-job-ok', document: d3 },
  { name: 'report-detail-ok', document: d4 },
  { name: 'report-download-ok', document: d5 },
  { name: 'report-share-create-ok', document: d6 },
  { name: 'report-share-list-ok', document: d7 },
  { name: 'report-share-revoke-ok', document: d8 },
  { name: 'report-share-read-ok', document: d9 },
];
