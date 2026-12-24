// The plans screen over a fake server: the synthetic plans, grants and assignment a spec serves and
// what an operator does with the page.

import { expect } from 'vitest';

import {
  ConsoleUnderTest,
  must,
  OPERATOR,
  page,
  SESSION_URL,
  sessionBody,
  settle,
} from '../console.test-support';

const BASE = '/internal/operator';
export const PLANS_URL = `${BASE}/plans?limit=100`;
export const GRANTS_URL = `${BASE}/support-grants/mine?limit=100`;
export const ORG = '00000000-0000-4000-8000-0000000000c1';
export const OTHER_ORG = '00000000-0000-4000-8000-0000000000c2';
export const ASSIGNMENT_URL = `${BASE}/orgs/${ORG}/plan-assignment`;
export const UNASSIGNED = '"00000000-0000-0000-0000-000000000000"';

export const planUrl = (code: string) => `${BASE}/plans/${code}`;
export const historyUrl = (code: string, cursor?: string) =>
  `${BASE}/plans/${code}?limit=20${cursor ? `&cursor=${cursor}` : ''}`;

export const planId = (seq: number) => `00000000-0000-7000-8000-0000000000${10 + seq}`;

export function plan(
  seq: number,
  code: string,
  revision: number,
  results: number | null,
  credit: number | null,
  label = `Example ${code}`,
): object {
  const limits = [
    results === null
      ? null
      : { metric: 'results', unit: 'result', period: 'month', limit: results },
    credit === null
      ? null
      : { metric: 'ai_credit', unit: 'micro_credit', period: 'month', limit: credit },
  ].filter((limit) => limit !== null);
  return {
    id: planId(seq),
    code,
    revision,
    label,
    limits,
    published_by: OPERATOR,
    published_at: '2030-01-08T09:00:00Z',
  };
}

export const STARTER = plan(1, 'example-starter', 2, 1_000, 500_000);
export const TEAM = plan(2, 'example-team', 3, 10_000, 5_000_000);

export const inHours = (hours: number) => new Date(Date.now() + hours * 3_600_000).toISOString();

export function grant(org = ORG, over: Readonly<Record<string, unknown>> = {}): object {
  return {
    id: `00000000-0000-7000-8000-00000000e${org.slice(-3)}`,
    org_id: org,
    operator_user_id: OPERATOR,
    scopes: ['billing:write'],
    project_ids: [],
    reason: 'Example ticket',
    state: 'approved',
    approved_by: OPERATOR,
    approved_at: inHours(-1),
    expires_at: inHours(4),
    revoked_at: null,
    created_at: inHours(-2),
    ...over,
  };
}

export function line(
  metric: 'results' | 'ai_credit',
  planLimit: number | null,
  used: number,
  ownCap: number | null = null,
): object {
  const unit = metric === 'results' ? 'result' : 'micro_credit';
  return { metric, unit, plan_limit: planLimit, own_cap: ownCap, used };
}

export const USAGE = [line('results', 10_000, 2_500), line('ai_credit', 5_000_000, 1_000_000)];

export function assignment(over: Readonly<Record<string, unknown>> = {}): object {
  return {
    status: 'assigned',
    id: '00000000-0000-7000-8000-0000000000aa',
    plan_revision_id: planId(2),
    plan_code: 'example-team',
    plan_revision: 3,
    label: 'Example example-team',
    effective_at: '2030-01-09T10:00:00Z',
    period: '2030-01',
    usage: USAGE,
    ...over,
  };
}

export const ASSIGNMENT_ETAG = '"00000000-0000-7000-8000-0000000000aa"';

export interface Served {
  readonly plans?: readonly object[];
  readonly grants?: readonly object[];
}

/** The page of a signed-in operator once the catalog and the grants have been answered. */
export async function screen(served: Served = {}): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/plans');
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  (await app.request('GET', PLANS_URL)).flush({
    items: served.plans ?? [STARTER, TEAM],
    next_cursor: null,
  });
  (await app.request('GET', GRANTS_URL)).flush({
    items: served.grants ?? [grant()],
    next_cursor: null,
  });
  await settle(() => must(document.querySelector('#assignment-title'), 'the assignment card'));
  return app;
}

export const byId = <T extends HTMLElement>(id: string) =>
  must(document.querySelector<T>(`#${id}`), id);

export function type(id: string, value: string): void {
  const input = byId<HTMLInputElement>(id);
  input.value = value;
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

/** Opens the select whose button is `id` and picks the option containing `text`. */
export async function pick(id: string, text: string): Promise<void> {
  (await settle(() => byId(id))).click();
  const option = await settle(() =>
    must(
      [...document.querySelectorAll<HTMLElement>('hlm-select-item')].find((item) =>
        item.textContent?.includes(text),
      ),
      text,
    ),
  );
  option.click();
}

/** Picks the organization and serves what reading it answers. */
export async function openOrg(
  app: ConsoleUnderTest,
  body: object = assignment(),
  etag = ASSIGNMENT_ETAG,
): Promise<void> {
  await pick('assignment-org', ORG.slice(-12));
  (await app.request('GET', ASSIGNMENT_URL)).flush(body, { headers: { ETag: etag } });
  await settle(() => byId('assignment-review'));
}

export const dialog = () => document.querySelector('[role="alertdialog"]');

/** Chooses a plan and opens the confirmation from a recent sign-in. */
export async function review(app: ConsoleUnderTest, code: string): Promise<void> {
  await pick('assignment-plan', code);
  await settle(() => {
    if (byId<HTMLButtonElement>('assignment-review').disabled) throw new Error('not offered yet');
  });
  byId('assignment-review').click();
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  await settle(() => must(dialog(), 'the confirmation'));
}

export const text = () => page.text().replace(/\s+/g, ' ');

/** The server's receipt for a move to the starter plan. */
export const RECEIPT = {
  id: '00000000-0000-7000-8000-0000000000ab',
  plan_revision_id: planId(1),
  limits: [],
  effective_at: '2030-01-12T14:00:00Z',
  support_grant_id: '00000000-0000-7000-8000-00000000e0c1',
  previous_plan_revision_id: planId(2),
};

/** The dialog's answer, by its label. */
export const answer = (name: string) =>
  must(
    [...(dialog()?.querySelectorAll('button') ?? [])].find(
      (button) => button.textContent?.trim() === name,
    ),
    name,
  );

/** Confirms a move to the starter plan and returns the change that leaves. */
export async function send(app: ConsoleUnderTest) {
  await review(app, 'example-starter');
  answer('Assign plan').click();
  return app.request('PUT', ASSIGNMENT_URL);
}

export const keyOf = (put: { request: { headers: { get(name: string): string | null } } }) =>
  put.request.headers.get('Idempotency-Key');

/** Sends a change that the server never answers. */
export async function sendUnanswered(app: ConsoleUnderTest) {
  const put = await send(app);
  app.fail(put, 500, 'internal_error');
  await settle(() => expect(text()).toContain('the plan may or may not have changed'));
  return put;
}
