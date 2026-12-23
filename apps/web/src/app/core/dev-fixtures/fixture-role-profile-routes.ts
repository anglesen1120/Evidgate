// The role profile routes the dev fixtures answer, kept in their own module so the hand-written
// route table stays within its size limit.
import type { FixtureRoute } from './fixture-routes';

export const ROLE_PROFILE_ROUTES: readonly FixtureRoute[] = [
  { operationId: 'listProjectRoleProfiles', method: 'GET', path: '/projects/{p}/role-profiles' },
  { operationId: 'createProjectRoleProfile', method: 'POST', path: '/projects/{p}/role-profiles' },
  { operationId: 'getProjectRoleProfile', method: 'GET', path: '/projects/{p}/role-profiles/{id}' },
  {
    operationId: 'saveProjectRoleProfile',
    method: 'PUT',
    path: '/projects/{p}/role-profiles/{id}',
  },
  {
    operationId: 'listProjectRoleProfileVersions',
    method: 'GET',
    path: '/projects/{p}/role-profiles/{id}/versions',
  },
];
