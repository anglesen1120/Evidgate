import { inject } from '@angular/core';
import { Router, type CanActivateFn } from '@angular/router';
import { isApiRequestError } from '@web/core/http/api-error';

import { OperatorApi } from '../api/operator-api';
import { SessionStore } from './session.store';

/**
 * Asks the server on every entry. Signed out goes to sign-in; any other failure lets the page load,
 * whose own read shows the error and is refused by the server if there is no session.
 */
export const requireSession: CanActivateFn = async (_route, state) => {
  const api = inject(OperatorApi);
  const session = inject(SessionStore);
  const router = inject(Router);
  try {
    await api.readSession();
    return true;
  } catch (failure) {
    if (!isApiRequestError(failure)) throw failure;
    if (failure.error.kind !== 'unauthenticated') return true;
    session.remember(state.url);
    return router.parseUrl('/sign-in');
  }
};
