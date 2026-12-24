// The support grant routes the dev fixtures answer. Kept in their own module so the hand-written
// route table stays within its size limit.
import type { FixtureRoute } from './fixture-routes';

export const SUPPORT_ROUTES: readonly FixtureRoute[] = [
  {
    operationId: 'listSupportGrants',
    method: 'GET',
    path: '/orgs/{o}/support-grants',
    cursorQueryParameter: 'cursor',
  },
  { operationId: 'approveSupportGrant', method: 'POST', path: '/support-grants/{g}/approve' },
  { operationId: 'revokeSupportGrant', method: 'POST', path: '/support-grants/{g}/revoke' },
];
