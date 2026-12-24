// The imported-identity routes the dev fixtures answer, with the single case read the resolve
// dialog needs. Kept apart so the hand-written route table stays within its size limit.
import type { FixtureRoute } from './fixture-routes';

export const CASE_MAPPING_ROUTES: readonly FixtureRoute[] = [
  {
    operationId: 'listCaseImportMappings',
    method: 'GET',
    path: '/projects/{p}/case-import-mappings',
  },
  {
    operationId: 'resolveCaseImportMapping',
    method: 'POST',
    path: '/case-import-mappings/{m}/resolve',
  },
  { operationId: 'getCase', method: 'GET', path: '/cases/{c}' },
];
