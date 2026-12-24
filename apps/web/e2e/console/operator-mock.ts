// The operator API as a specs-controlled fake behind `page.route`. Bodies start from the shared wire
// fixtures, so their member names are the ones the server is tested against.
import type { Page, Request, Route } from '@playwright/test';

import historyWire from '../../../../fixtures/operator-console/settings-history.json';
import settingsWire from '../../../../fixtures/operator-console/settings.json';
import sessionWire from '../../../../fixtures/operator-console/session.json';
import { type AiGroup, AiMock } from './ai-mock';
import { isMail, MAIL_ENDPOINTS, type MailEndpoint, MailMock } from './mail-mock';
import { isPlans, type PlanEndpoint, planEndpoint, PlanMock } from './plans-mock';
import { type Provider, SignInMock } from './sign-in-mock';

/** The page's clock: the prototype's example afternoon. */
export const NOW = '2030-01-12T14:00:00Z';
export const OPERATOR = '00000000-0000-4000-8000-00000000a001';
const OTHER_OPERATOR = '00000000-0000-4000-8000-00000000a002';
const GROUP = 'identity.api_token';
const REQUEST_ID = 'req-example-0007';

type TokenEndpoint = 'session' | 'signOut' | 'settings' | 'history' | 'publish' | 'authStart';
type SignInAction = 'settings' | 'history' | 'publish';
type AiEndpoint =
  | 'aiOverview'
  | 'aiModels'
  | 'aiModelsHistory'
  | 'aiModelsPublish'
  | 'aiCap'
  | 'aiCapHistory'
  | 'aiCapPublish'
  | 'aiSwitch';
export type Endpoint =
  TokenEndpoint | AiEndpoint | MailEndpoint | PlanEndpoint | `${Provider}-${SignInAction}`;

export interface Refusal {
  readonly kind: 'refuse';
  readonly status: number;
  readonly code: string;
  readonly path?: string;
  readonly reason?: string;
  readonly retryAfter?: number;
}

export type Answer = Refusal | { readonly kind: 'lost' } | { readonly kind: 'hold' };

export const refuse = (
  status: number,
  code: string,
  more: { path?: string; reason?: string; retryAfter?: number } = {},
): Refusal => ({ kind: 'refuse', status, code, ...more });

interface Revision {
  readonly seq: number;
  readonly days: number;
  readonly actor: string | null;
  readonly at: string;
}

const revisionId = (seq: number): string =>
  `00000000-0000-7000-8000-${String(seq).padStart(12, '0')}`;

export const FIRST: Revision = { seq: 1, days: 730, actor: null, at: '2030-01-02T08:00:00Z' };
export const HISTORY: readonly Revision[] = [
  FIRST,
  { seq: 2, days: 365, actor: OTHER_OPERATOR, at: '2030-01-04T15:30:00Z' },
  { seq: 3, days: 90, actor: OPERATOR, at: '2030-01-10T09:00:00Z' },
];

function wireRevision({ seq, actor, at }: Revision): object {
  return {
    id: revisionId(seq),
    seq,
    actor_type: actor === null ? 'system' : 'operator',
    actor_id: actor,
    request_id: `req-example-${String(seq).padStart(4, '0')}`,
    created_at: at,
  };
}

export class OperatorMock {
  /** Every request the page made to the operator API, as `METHOD path`. */
  readonly calls: string[] = [];
  revisions: Revision[] = [...HISTORY];
  pageSize = 20;
  readonly signIn = new SignInMock();
  readonly ai = new AiMock();
  readonly mail = new MailMock();
  readonly plans = new PlanMock();
  /** False once the sign-in is too old for a secret or a platform command. */
  recentSignIn = true;
  private readonly scripted = new Map<Endpoint, Answer>();
  private signedIn = true;
  private skipped = 0;
  private readonly started = Date.now();

  private constructor(private readonly page: Page) {}

  static async install(page: Page): Promise<OperatorMock> {
    const mock = new OperatorMock(page);
    await page.clock.install({ time: new Date(NOW) });
    await page.route(
      (url) =>
        url.pathname.startsWith('/internal/operator/') &&
        !url.pathname.startsWith('/internal/operator/console/'),
      (route) => mock.handle(route),
    );
    return mock;
  }

  /** Every later call of `endpoint` gets this answer until `restore`. */
  script(endpoint: Endpoint, answer: Answer): void {
    this.scripted.set(endpoint, answer);
  }

  restore(endpoint: Endpoint): void {
    this.scripted.delete(endpoint);
  }

  /** Someone else publishes, so the revision this page holds goes stale. */
  supersede(days: number): void {
    const seq = this.revisions.length + 1;
    this.revisions.push({ seq, days, actor: OTHER_OPERATOR, at: '2030-01-12T13:55:00Z' });
  }

  /** The server no longer knows the session: every later call is a 401. */
  endSession(): void {
    this.signedIn = false;
  }

  /** Jumps the page's clock and the server's together. */
  async elapse(milliseconds: number): Promise<void> {
    this.skipped += milliseconds;
    await this.page.clock.fastForward(milliseconds);
  }

  private get head(): Revision {
    return this.revisions[this.revisions.length - 1] ?? FIRST;
  }

  private async handle(route: Route): Promise<void> {
    const request = route.request();
    const url = new URL(request.url());
    this.calls.push(`${request.method()} ${url.pathname}`);
    const endpoint = endpointOf(request.method(), url.pathname);
    if (endpoint === null) return route.fulfill({ status: 404 });
    const scripted = this.scripted.get(endpoint);
    if (scripted?.kind === 'hold') return;
    if (scripted?.kind === 'lost') return route.abort('connectionfailed');
    if (scripted) return this.refused(route, scripted);
    // An aborted navigation leaves the page where it is: the moment before Google answers.
    if (endpoint === 'authStart') return route.abort('aborted');
    if (!this.signedIn) return this.refused(route, refuse(401, 'unauthenticated'));
    if (isSignIn(endpoint)) return this.signInAnswer(route, request, endpoint);
    if (isAi(endpoint)) return this.aiAnswer(route, request, endpoint);
    if (isMail(endpoint)) return this.mailAnswer(route, request, endpoint);
    if (isPlans(endpoint)) return this.plansAnswer(route, request, endpoint);
    switch (endpoint) {
      case 'session':
        return this.json(route, this.session());
      case 'signOut':
        this.signedIn = false;
        return route.fulfill({ status: 204, headers: this.headers() });
      case 'settings':
        return this.settings(route);
      case 'history':
        return this.json(route, this.history(url.searchParams.get('cursor')));
      case 'publish':
        return this.publish(route, request);
    }
  }

  private signInAnswer(
    route: Route,
    request: Request,
    endpoint: `${Provider}-${SignInAction}`,
  ): Promise<void> {
    const [provider, action] = endpoint.split('-') as [Provider, SignInAction];
    if (action === 'history') return this.json(route, this.signIn.history(provider));
    if (action === 'publish') {
      if (request.headers()['if-match'] !== this.signIn.etag(provider)) {
        return this.refused(route, refuse(412, 'precondition_failed'));
      }
      this.signIn.publish(provider, request.postDataJSON(), NOW);
    }
    const etag = this.signIn.etag(provider);
    return this.json(route, this.signIn.view(provider), { etag });
  }

  private aiAnswer(route: Route, request: Request, endpoint: AiEndpoint): Promise<void> {
    const group: AiGroup = endpoint.startsWith('aiCap') ? 'ai.spend' : 'ai';
    if (endpoint === 'aiOverview') return this.json(route, this.ai.overview());
    if (endpoint === 'aiSwitch') return this.switched(route, request);
    if (endpoint.endsWith('History')) return this.json(route, this.ai.history(group));
    if (endpoint.endsWith('Publish')) {
      if (request.headers()['if-match'] !== this.ai.etag(group)) {
        return this.refused(route, refuse(412, 'precondition_failed'));
      }
      this.ai.publish(group, request.postDataJSON(), NOW);
    }
    return this.json(route, this.ai.view(group), { etag: this.ai.etag(group) });
  }

  private mailAnswer(route: Route, request: Request, endpoint: MailEndpoint): Promise<void> {
    const sent = {
      ifMatch: request.headers()['if-match'],
      body: (): unknown => request.postDataJSON(),
    };
    const reply = this.mail.answer(endpoint, sent, NOW);
    if (reply === null) return this.refused(route, refuse(412, 'precondition_failed'));
    const { status, body, etag } = reply;
    const headers = this.headers(etag === undefined ? {} : { etag });
    return route.fulfill({ status, json: body, headers });
  }

  private plansAnswer(route: Route, request: Request, endpoint: PlanEndpoint): Promise<void> {
    const sent = {
      path: new URL(request.url()).pathname,
      ifMatch: request.headers()['if-match'],
      body: (): unknown => request.postDataJSON(),
    };
    const reply = this.plans.answer(endpoint, sent, NOW);
    if (reply === null) return this.refused(route, refuse(412, 'precondition_failed'));
    const { status, body, etag } = reply;
    const headers = this.headers(etag === undefined ? {} : { etag });
    return route.fulfill({ status, json: body, headers });
  }

  private switched(route: Route, request: Request): Promise<void> {
    if (request.headers()['if-match'] !== this.ai.switchEtag()) {
      return this.refused(route, refuse(412, 'precondition_failed'));
    }
    const sent = request.postDataJSON() as { mode: string; reason?: string };
    this.ai.setSwitch(sent.mode, sent.reason ?? null, NOW);
    return this.json(
      route,
      { ...this.ai.switchState(), set_by: OPERATOR },
      { etag: this.ai.switchEtag() },
    );
  }

  private headers(more: Record<string, string> = {}): Record<string, string> {
    const now = Date.parse(NOW) + this.skipped + (Date.now() - this.started);
    return { date: new Date(now).toUTCString(), ...more };
  }

  private json(route: Route, body: object, more: Record<string, string> = {}): Promise<void> {
    return route.fulfill({ json: body, headers: this.headers(more) });
  }

  private refused(route: Route, answer: Refusal): Promise<void> {
    const { status, code, path, reason = 'out_of_range', retryAfter } = answer;
    const error = {
      code,
      message: 'refused',
      request_id: REQUEST_ID,
      retryable: status === 429 || status === 503,
      details: path === undefined ? [] : [{ path, reason }],
    };
    const headers = retryAfter === undefined ? {} : { 'retry-after': String(retryAfter) };
    return route.fulfill({ status, json: { error }, headers: this.headers(headers) });
  }

  private session(): object {
    const now = Date.parse(NOW) + this.skipped;
    return {
      ...sessionWire,
      display_id: OPERATOR,
      idle_expires_at: new Date(now + 30 * 60_000).toISOString(),
      absolute_expires_at: new Date(now + 7 * 3_600_000).toISOString(),
      signed_in_recently: this.recentSignIn,
    };
  }

  private settings(route: Route): Promise<void> {
    const head = this.head;
    const body = {
      ...settingsWire,
      group: GROUP,
      revision: wireRevision(head),
      fields: { max_lifetime_days: head.days },
      secrets: {},
    };
    return this.json(route, body, { etag: `"${revisionId(head.seq)}"` });
  }

  private history(cursor: string | null): object {
    const newest = [...this.revisions].reverse();
    const from = cursor === null ? 0 : Number(cursor);
    const items = newest.slice(from, from + this.pageSize).map((revision) => {
      const before = this.revisions.find((other) => other.seq === revision.seq - 1);
      return {
        ...historyWire.items[0],
        ...wireRevision(revision),
        predecessor_id: before ? revisionId(before.seq) : null,
        before: before ? { max_lifetime_days: before.days } : null,
        after: { max_lifetime_days: revision.days },
        previous_hash: before ? `example-hash-000${before.seq}` : null,
        new_hash: `example-hash-000${revision.seq}`,
        changed_secrets: [],
      };
    });
    const next = from + this.pageSize;
    return { ...historyWire, items, next_cursor: next < newest.length ? String(next) : null };
  }

  private publish(route: Route, request: Request): Promise<void> {
    if (request.headers()['if-match'] !== `"${revisionId(this.head.seq)}"`) {
      return this.refused(route, refuse(412, 'precondition_failed'));
    }
    const sent = request.postDataJSON() as { fields: { max_lifetime_days: number } };
    const seq = this.head.seq + 1;
    this.revisions.push({ seq, days: sent.fields.max_lifetime_days, actor: OPERATOR, at: NOW });
    return this.settings(route);
  }
}

function isSignIn(endpoint: Endpoint): endpoint is `${Provider}-${SignInAction}` {
  // The mail endpoints carry no hyphen.
  return endpoint.includes('-');
}

function isAi(endpoint: Endpoint): endpoint is AiEndpoint {
  return endpoint.startsWith('ai');
}

const AI_ENDPOINTS: Readonly<Record<string, AiEndpoint>> = {
  'GET /internal/operator/ai': 'aiOverview',
  'GET /internal/operator/settings/ai': 'aiModels',
  'GET /internal/operator/settings/ai/history': 'aiModelsHistory',
  'PUT /internal/operator/settings/ai': 'aiModelsPublish',
  'GET /internal/operator/settings/ai.spend': 'aiCap',
  'GET /internal/operator/settings/ai.spend/history': 'aiCapHistory',
  'PUT /internal/operator/ai-spend/global-cap': 'aiCapPublish',
  'POST /internal/operator/healing/switch': 'aiSwitch',
};

function signInEndpoints(provider: Provider): Record<string, Endpoint> {
  const group = `/internal/operator/settings/signin.${provider}`;
  return {
    [`GET ${group}`]: `${provider}-settings`,
    [`GET ${group}/history`]: `${provider}-history`,
    [`PUT ${group}`]: `${provider}-publish`,
  };
}

function endpointOf(method: string, path: string): Endpoint | null {
  const group = `/internal/operator/settings/${GROUP}`;
  const known: Record<string, Endpoint> = {
    ...signInEndpoints('google'),
    ...signInEndpoints('entra'),
    ...MAIL_ENDPOINTS,
    ...AI_ENDPOINTS,
    'GET /internal/operator/session': 'session',
    'POST /internal/operator/session/sign-out': 'signOut',
    'GET /internal/operator/auth/start': 'authStart',
    [`GET ${group}`]: 'settings',
    [`GET ${group}/history`]: 'history',
    [`PUT ${group}`]: 'publish',
  };
  return known[`${method} ${path}`] ?? planEndpoint(method, path);
}
