// The eight tracker-connection routes the fixture scenario answers. Kept in their own module so
// the hand-written route table stays within its size limit; the scenario holds the state.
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
];
