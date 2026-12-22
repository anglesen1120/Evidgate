// Catalog samples for the eight tracker-connection operations. The stateful scenario in
// `fixture-tracker.ts` answers these routes itself (connection state, paged preview, sync that
// advances); these documents are the contract-checked default answer of each, built from the same
// seed (`fixture-tracker-seed.ts`): one active Jira connection, its resources, the first preview
// page, a complete import and the seeded sync status. The preview page marks every item
// `becomes: requirement` so the corpus carries no `tracker_item` string the bundle gate would
// mistake for a leak of the production `tracker_items` counter.
import d1 from '../../../../../../fixtures/web-api/tracker-connections-list-ok/input.json';
import d2 from '../../../../../../fixtures/web-api/tracker-authorize-ok/input.json';
import d3 from '../../../../../../fixtures/web-api/tracker-disconnect-ok/input.json';
import d4 from '../../../../../../fixtures/web-api/tracker-resources-ok/input.json';
import d5 from '../../../../../../fixtures/web-api/tracker-import-preview-ok/input.json';
import d6 from '../../../../../../fixtures/web-api/tracker-import-ok/input.json';
import d7 from '../../../../../../fixtures/web-api/tracker-sync-request-ok/input.json';
import d8 from '../../../../../../fixtures/web-api/tracker-sync-status-ok/input.json';
import d9 from '../../../../../../fixtures/web-api/tracker-bugs-list-ok/input.json';
import d10 from '../../../../../../fixtures/web-api/tracker-item-links-list-ok/input.json';
import d11 from '../../../../../../fixtures/web-api/tracker-item-link-create-ok/input.json';
import d12 from '../../../../../../fixtures/web-api/tracker-item-link-delete-ok/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_TRACKER_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'tracker-connections-list-ok', document: d1 },
  { name: 'tracker-authorize-ok', document: d2 },
  { name: 'tracker-disconnect-ok', document: d3 },
  { name: 'tracker-resources-ok', document: d4 },
  { name: 'tracker-import-preview-ok', document: d5 },
  { name: 'tracker-import-ok', document: d6 },
  { name: 'tracker-sync-request-ok', document: d7 },
  { name: 'tracker-sync-status-ok', document: d8 },
  { name: 'tracker-bugs-list-ok', document: d9 },
  { name: 'tracker-item-links-list-ok', document: d10 },
  { name: 'tracker-item-link-create-ok', document: d11 },
  { name: 'tracker-item-link-delete-ok', document: d12 },
];
