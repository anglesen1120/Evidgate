// The tenants screen over a fake server: the lists it reads on arrival and the grants in them.

import { ConsoleUnderTest, must, SESSION_URL, sessionBody, settle } from '../console.test-support';
import { inHours } from '../plans/plans.test-support';

export const ORG_A = '00000000-0000-4000-8000-0000000000a1';
export const ORG_B = '00000000-0000-4000-8000-0000000000b2';
export const PROJECT = '00000000-0000-4000-8000-0000000000d1';

export const DIRECTORY_URL = '/internal/operator/orgs?limit=20';
export const MINE_URL = '/internal/operator/support-grants/mine?limit=100';
export const FILE_URL = '/internal/operator/support-grants';
export const usageUrl = (org: string): string => `/internal/operator/orgs/${org}/usage`;
export const projectsUrl = (org: string): string =>
  `/internal/operator/orgs/${org}/projects?limit=100`;
export const relinquishUrl = (id: string): string =>
  `/internal/operator/support-grants/${id}/relinquish`;

export const row = (id: string, status = 'active'): object => ({ id, status });

export const grantId = (n: number): string => `00000000-0000-7000-8000-00000000e00${n}`;

export function accessGrant(
  n: number,
  org: string,
  scopes: readonly string[],
  over: Readonly<Record<string, unknown>> = {},
): object {
  return {
    id: grantId(n),
    org_id: org,
    scopes,
    project_ids: scopes.includes('project:read') ? [PROJECT] : [],
    reason: 'Example ticket',
    state: 'approved',
    expires_at: inHours(4),
    created_at: inHours(-2),
    ...over,
  };
}

export function usageLine(over: Readonly<Record<string, unknown>> = {}): object {
  return {
    metric: 'evidence.results',
    scope: 'org',
    used: 1200,
    limit: 5000,
    warned_at: null,
    blocked_at: null,
    retry_after_seconds: null,
    unavailable_reason: null,
    projects: [],
    projects_status: 'ok',
    ...over,
  };
}

export const usageBody = (metrics: readonly object[] = [usageLine()]): object => ({
  period: '2030-01',
  project: null,
  metrics,
  next_cursor: null,
});

export interface Arrival {
  readonly url?: string;
  readonly rows?: readonly object[];
  readonly cursor?: string | null;
  readonly grants?: readonly object[];
  /** The sign-in is too old for a secret or a platform command. */
  readonly staleSignIn?: boolean;
}

/** A signed-in operator on the screen, with the directory and their requests answered. */
export async function arrive(arrival: Arrival = {}): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start(arrival.url ?? '/tenants');
  (await app.request('GET', SESSION_URL)).flush({
    ...sessionBody(),
    signed_in_recently: arrival.staleSignIn !== true,
  });
  const [directory, mine] = await Promise.all([
    app.request('GET', DIRECTORY_URL),
    app.request('GET', MINE_URL),
  ]);
  directory.flush({
    items: arrival.rows ?? [row(ORG_A), row(ORG_B, 'suspended')],
    next_cursor: arrival.cursor ?? null,
  });
  mine.flush({ items: arrival.grants ?? [], next_cursor: null });
  await settle(() => must(document.querySelector('ops-tenant-directory'), 'the screen'));
  return app;
}

/** Answers the next read of the operator's requests. */
export async function serveMine(app: ConsoleUnderTest, grants: readonly object[]): Promise<void> {
  (await app.request('GET', MINE_URL)).flush({ items: grants, next_cursor: null });
}

/** Every read of something inside an organization that left the console and is unanswered. */
export const tenantReads = (app: ConsoleUnderTest) =>
  app.http.match((request) => request.url.includes('/orgs/'));

/** The open organization's part of the screen. */
export const organization = (): string =>
  (document.querySelector('ops-tenant-organization')?.textContent ?? '').replace(/\s+/g, ' ');

export const focused = (): string =>
  (document.activeElement?.textContent ?? '').replace(/\s+/g, ' ').trim();
