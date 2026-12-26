// The organization directory, one organization's reads and the operator's support requests behind
// the operator API fake. Ids, names and numbers are synthetic.
import type { Page, Route } from '@playwright/test';

import { NOW, type Refusal } from './operator-mock';

export const ORG_A = '00000000-0000-4000-8000-0000000000a1';
export const ORG_B = '00000000-0000-4000-8000-0000000000a2';
export const PROJECT = '00000000-0000-4000-8000-0000000000d1';

export type TenantEndpoint = 'orgs' | 'usage' | 'projects' | 'mine' | 'file' | 'giveBack';

export interface MockGrant {
  id: string;
  org_id: string;
  scopes: readonly string[];
  state: 'requested' | 'approved' | 'revoked' | 'expired';
  expires_at: string;
  created_at: string;
}

const inHours = (hours: number): string =>
  new Date(Date.parse(NOW) + hours * 3_600_000).toISOString();

export function mockGrant(
  n: number,
  org: string,
  scopes: readonly string[],
  state: MockGrant['state'] = 'approved',
  hours = 4,
): MockGrant {
  return {
    id: `00000000-0000-7000-8000-00000000e00${n}`,
    org_id: org,
    scopes,
    state,
    expires_at: inHours(hours),
    created_at: inHours(-2),
  };
}

const metric = (name: string, used: number | null, limit: number, more: object = {}): object => ({
  metric: name,
  scope: 'org',
  used,
  limit,
  warned_at: null,
  blocked_at: null,
  retry_after_seconds: null,
  unavailable_reason: used === null ? 'meter_unreadable' : null,
  projects: [],
  projects_status: 'ok',
  ...more,
});

function endpointOf(method: string, path: string): TenantEndpoint | null {
  const rest = path.slice('/internal/operator'.length);
  if (method === 'GET' && rest === '/orgs') return 'orgs';
  if (method === 'GET' && /^\/orgs\/[^/]+\/usage$/.test(rest)) return 'usage';
  if (method === 'GET' && /^\/orgs\/[^/]+\/projects$/.test(rest)) return 'projects';
  if (method === 'GET' && rest === '/support-grants/mine') return 'mine';
  if (method === 'POST' && rest === '/support-grants') return 'file';
  if (method === 'POST' && /^\/support-grants\/[^/]+\/relinquish$/.test(rest)) return 'giveBack';
  return null;
}

export class TenantsMock {
  orgs: { id: string; status: string; self_signed_up: boolean }[] = [
    { id: ORG_A, status: 'active', self_signed_up: false },
    { id: ORG_B, status: 'suspended', self_signed_up: true },
  ];
  grants: MockGrant[] = [];
  private readonly scripted = new Map<TenantEndpoint, Refusal | { readonly kind: 'hold' }>();

  /** Install after the operator mock: it answers first, and passes the rest on. */
  static async install(page: Page): Promise<TenantsMock> {
    const mock = new TenantsMock();
    await page.route(
      (url) => url.pathname.startsWith('/internal/operator/'),
      (route) => mock.handle(route),
    );
    return mock;
  }

  script(endpoint: TenantEndpoint, answer: Refusal | { readonly kind: 'hold' }): void {
    this.scripted.set(endpoint, answer);
  }

  private async handle(route: Route): Promise<void> {
    const request = route.request();
    const url = new URL(request.url());
    const endpoint = endpointOf(request.method(), url.pathname);
    if (endpoint === null) return route.fallback();
    const scripted = this.scripted.get(endpoint);
    if (scripted?.kind === 'hold') return;
    if (scripted) return this.refused(route, scripted);
    switch (endpoint) {
      case 'orgs':
        return this.json(route, { items: this.orgs, next_cursor: null });
      case 'usage':
        return this.json(route, {
          period: '2030-01',
          project: null,
          metrics: [
            metric('evidence.results', 1_200, 5_000, { limit_source: 'plan' }),
            metric('ai.credit', 410, 500, { warned_at: '2030-01-11T09:00:00Z' }),
            metric('storage.bytes', null, 1_000),
          ],
          next_cursor: null,
        });
      case 'projects':
        return this.json(route, {
          items: [{ id: PROJECT, name: 'example-project', status: 'active' }],
          next_cursor: null,
        });
      case 'mine':
        return this.json(route, { items: this.grants, next_cursor: null });
      case 'file':
        return this.file(route);
      case 'giveBack':
        return this.giveBack(route, url.pathname.split('/').at(-2) ?? '');
    }
  }

  private file(route: Route): Promise<void> {
    const sent = route.request().postDataJSON() as { org_id: string; scopes: string[] };
    const grant = mockGrant(9, sent.org_id, sent.scopes, 'requested', 24);
    this.grants = [grant, ...this.grants];
    return this.json(
      route,
      { id: grant.id, state: grant.state, expires_at: grant.expires_at },
      201,
    );
  }

  private giveBack(route: Route, id: string): Promise<void> {
    this.grants = this.grants.map((grant) =>
      grant.id === id ? { ...grant, state: 'revoked' } : grant,
    );
    return this.json(route, { id, state: 'revoked' });
  }

  private json(route: Route, body: object, status = 200): Promise<void> {
    return route.fulfill({ status, json: body, headers: { date: new Date(NOW).toUTCString() } });
  }

  private refused(route: Route, { status, code, path }: Refusal): Promise<void> {
    const error = {
      code,
      message: 'refused',
      request_id: 'req-example-0007',
      retryable: status === 503,
      details: path === undefined ? [] : [{ path, reason: 'invalid' }],
    };
    return this.json(route, { error }, status);
  }
}
