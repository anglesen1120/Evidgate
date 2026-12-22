// The tracker routes the dev fixtures answer. Kept in their own module so the hand-written route
// table stays within its size limit; the connection scenario holds its state.
import type { FixtureRoute } from './fixture-routes';

export const TRACKER_ROUTES: readonly FixtureRoute[] = [
  {
    operationId: 'listTrackerConnections',
    method: 'GET',
    path: '/projects/{p}/tracker-connections',
  },
  {
    operationId: 'authorizeTrackerConnection',
    method: 'POST',
    path: '/projects/{p}/tracker-connections/{provider}/authorize',
  },
  {
    operationId: 'disconnectTrackerConnection',
    method: 'DELETE',
    path: '/projects/{p}/tracker-connections/{c}',
  },
  {
    operationId: 'listTrackerImportResources',
    method: 'GET',
    path: '/projects/{p}/tracker-connections/{c}/resources',
  },
  {
    operationId: 'previewTrackerImport',
    method: 'POST',
    path: '/projects/{p}/tracker-connections/{c}/import-preview',
  },
  {
    operationId: 'importTrackerIssues',
    method: 'POST',
    path: '/projects/{p}/tracker-connections/{c}/import',
  },
  {
    operationId: 'requestTrackerSync',
    method: 'POST',
    path: '/projects/{p}/tracker-connections/{c}/sync',
  },
  {
    operationId: 'getTrackerSyncStatus',
    method: 'GET',
    path: '/projects/{p}/tracker-connections/{c}/sync',
  },
  // Bug links are answered from the corpus alone; the stateful scenario does not match them.
  { operationId: 'listTrackerBugs', method: 'GET', path: '/projects/{p}/tracker-bugs' },
  { operationId: 'listTrackerItemLinks', method: 'GET', path: '/projects/{p}/tracker-item-links' },
  {
    operationId: 'createTrackerItemLink',
    method: 'POST',
    path: '/projects/{p}/tracker-item-links',
  },
  {
    operationId: 'deleteTrackerItemLink',
    method: 'DELETE',
    path: '/projects/{p}/tracker-item-links/{l}',
  },
];
