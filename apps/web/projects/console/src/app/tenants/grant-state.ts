// What a support grant lets this console do right now. The server's state says nothing about a
// deadline that passed since the list was read, so that is judged here.

import type { SupportGrant } from '../plans/plan-wire';

export const PROJECT_READ = 'project:read';
export const USAGE_READ = 'usage:read';
export const BILLING_WRITE = 'billing:write';

export type Scope = typeof PROJECT_READ | typeof USAGE_READ | typeof BILLING_WRITE;

export type GrantState = 'requested' | 'approved' | 'revoked' | 'expired';

/** Milliseconds left until a server instant, by the server's clock. */
export type MsUntil = (instant: string) => number;

export function grantState(grant: SupportGrant, msUntil: MsUntil): GrantState | null {
  const { state, expiresAt } = grant;
  if (state === 'revoked' || state === 'expired') return state;
  if (state !== 'requested' && state !== 'approved') return null;
  return expiresAt !== null && msUntil(expiresAt) > 0 ? state : 'expired';
}

/** The grants that open `orgId` now, leaving out those a read has since found not to. */
export function liveGrants(
  grants: readonly SupportGrant[],
  orgId: string,
  msUntil: MsUntil,
  refused: ReadonlySet<string>,
): SupportGrant[] {
  return grants.filter(
    (grant) =>
      grant.orgId === orgId && !refused.has(grant.id) && grantState(grant, msUntil) === 'approved',
  );
}

/** Which grants carry `scope`; a change means what was read under them has to be read again. */
export const coveredBy = (grants: readonly SupportGrant[], scope: Scope): string =>
  grants
    .filter((grant) => grant.scopes.includes(scope))
    .map((grant) => grant.id)
    .sort()
    .join(' ');
