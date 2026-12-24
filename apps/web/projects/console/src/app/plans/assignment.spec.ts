import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  type ConsoleUnderTest,
  must,
  page,
  SESSION_URL,
  sessionBody,
  settle,
} from '../console.test-support';
import {
  assignment,
  ASSIGNMENT_ETAG,
  ASSIGNMENT_URL,
  byId,
  dialog,
  grant,
  inHours,
  line,
  openOrg,
  ORG,
  OTHER_ORG,
  pick,
  plan,
  planId,
  planUrl,
  review,
  screen,
  text,
  type,
  UNASSIGNED,
} from './plans.test-support';

const receipt = {
  id: '00000000-0000-7000-8000-0000000000ab',
  plan_revision_id: planId(1),
  limits: [],
  effective_at: '2030-01-12T14:00:00Z',
  support_grant_id: '00000000-0000-7000-8000-00000000e0c1',
  previous_plan_revision_id: planId(2),
};

const reads = (app: ConsoleUnderTest) =>
  app.http.match((request) => request.url.includes('/orgs/'));

/** The dialog's answer, by its label. */
const answer = (name: string) =>
  must(
    [...(dialog()?.querySelectorAll('button') ?? [])].find(
      (button) => button.textContent?.trim() === name,
    ),
    name,
  );

/** Confirms a move to the starter plan and returns the change that leaves. */
async function send(app: ConsoleUnderTest) {
  await review(app, 'example-starter');
  answer('Assign plan').click();
  return app.request('PUT', ASSIGNMENT_URL);
}

/** The server's assignment after someone else moved the organization to another plan. */
const MOVED = assignment({
  id: '00000000-0000-7000-8000-0000000000ac',
  plan_revision_id: planId(7),
  plan_code: 'example-pilot',
  plan_revision: 1,
});
const MOVED_ETAG = '"00000000-0000-7000-8000-0000000000ac"';

const keyOf = (put: { request: { headers: { get(name: string): string | null } } }) =>
  put.request.headers.get('Idempotency-Key');

/** Sends a change that the server never answers. */
async function sendUnanswered(app: ConsoleUnderTest) {
  const put = await send(app);
  app.fail(put, 500, 'internal_error');
  await settle(() => expect(text()).toContain('the plan may or may not have changed'));
  return put;
}

async function reread(app: ConsoleUnderTest, body: object, etag: string): Promise<void> {
  page.button('Read the assignment').click();
  (await app.request('GET', ASSIGNMENT_URL)).flush(body, { headers: { ETag: etag } });
  await settle(() => byId('assignment-review'));
}

describe('one organization on the plans screen', () => {
  provideLayoutTestStubs();
  afterEach(() => {
    vi.useRealTimers();
  });

  it('reads no organization without a live billing grant', async () => {
    const app = await screen({
      grants: [
        grant(ORG, { state: 'requested', expires_at: null }),
        grant(ORG, { expires_at: inHours(-1) }),
        grant(OTHER_ORG, { scopes: ['project:read'] }),
      ],
    });

    await settle(() => expect(text()).toContain('No organization data was read.'));
    expect(document.querySelector('#assignment-org')).toBeNull();
    expect(reads(app)).toEqual([]);
  });

  it('reads an organization only once the operator picks it', async () => {
    const app = await screen();
    await settle(() => byId('assignment-org'));
    expect(reads(app)).toEqual([]);

    await openOrg(app);

    expect(text()).toContain(ORG);
    expect(text()).toContain('example-team · revision 3');
    expect(text()).toContain('2,500 / not available / 7,500');
    expect(text()).toContain('1,000,000 / 4,000,000');
  });

  it('names whether the plan or the organization cap limits, and says when neither does', async () => {
    const app = await screen();
    await openOrg(
      app,
      assignment({ usage: [line('results', 10_000, 500, 800), line('ai_credit', null, 40)] }),
    );

    expect(text()).toContain("800 (the organization's own cap; the plan allows 10,000)");
    expect(text()).toContain('500 / not available / 300');
    expect(text()).toContain('40 / no limit');
  });

  it('shows use the server did not send as not available, and nothing left once used up', async () => {
    const app = await screen();
    await openOrg(app, assignment({ usage: [line('results', 1_000, 1_200)] }));

    expect(text()).toContain('1,200 / not available / 0');
    expect(text()).toContain('not available / not available');
    // Unknown use is not the same as none left: only the results line is exhausted.
    expect(text().match(/Allowance exhausted/g)).toHaveLength(1);
  });

  it('confirms a smaller plan with the organization, both plans and what is left', async () => {
    const app = await screen();
    await openOrg(app);

    await review(app, 'example-starter');

    const said = dialog()?.textContent?.replace(/\s+/g, ' ') ?? '';
    expect(said).toContain('Assign a smaller plan?');
    expect(said).toContain(ORG);
    expect(said).toContain('example-team · revision 3');
    expect(said).toContain('example-starter · revision 2');
    expect(said).toContain('Nothing already recorded is changed.');
    expect(said).toContain('2030-01');
    expect(said).toContain('new use is refused; there is no overage');
    const rows = [...(dialog()?.querySelectorAll('tbody tr') ?? [])].map((row) =>
      [...row.children].map((cell) => cell.textContent?.replace(/\s+/g, ' ').trim()),
    );
    expect(rows).toEqual([
      ['Results 2,500 used, new limit 1,000', '7,500', '0'],
      ['AI credit (micro-units) 1,000,000 used, new limit 500,000', '4,000,000', '0'],
    ]);
    answer('Cancel').click();
    await settle(() => expect(dialog()).toBeNull());
    await settle(() => expect(document.activeElement).toBe(byId('assignment-review')));
    await app.expectNoPublish();
  });

  it('does not call a first assignment or a larger plan smaller', async () => {
    const app = await screen();
    await openOrg(
      app,
      assignment({
        status: 'unassigned',
        id: null,
        plan_revision_id: null,
        plan_code: null,
        plan_revision: null,
        label: null,
        effective_at: null,
        usage: [line('results', null, 0), line('ai_credit', null, 0)],
      }),
      UNASSIGNED,
    );
    expect(text()).toContain('Not assigned');

    await review(app, 'example-team');

    expect(dialog()?.textContent).toContain('Assign this plan?');
    expect(dialog()?.textContent).not.toContain('new use is refused');
  });

  it('says only the organization read was refused, and keeps the catalog', async () => {
    const app = await screen();
    await pick('assignment-org', ORG.slice(-12));

    app.fail(await app.request('GET', ASSIGNMENT_URL), 403, 'forbidden');

    await settle(() => expect(text()).toContain('may not read this organization'));
    expect(text()).toContain('The plan catalog is not affected.');
    expect(text()).toContain('example-team');
  });

  it('offers no change to the plan the organization already has', async () => {
    const app = await screen();
    await openOrg(app);

    await pick('assignment-plan', 'example-team');

    await settle(() => expect(text()).toContain('This is the current plan.'));
    expect(byId<HTMLButtonElement>('assignment-review').disabled).toBe(true);
  });

  it('assigns over the assignment it read, under a new request key, and reads it again', async () => {
    const app = await screen();
    await openOrg(app);

    const put = await send(app);

    expect(put.request.headers.get('If-Match')).toBe(ASSIGNMENT_ETAG);
    expect(put.request.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    expect(put.request.body).toEqual({ plan_revision_id: planId(1) });
    put.flush(receipt);
    (await app.request('GET', ASSIGNMENT_URL)).flush(
      assignment({ plan_revision_id: planId(1), plan_code: 'example-starter', plan_revision: 2 }),
      { headers: { ETag: '"00000000-0000-7000-8000-0000000000ab"' } },
    );
    await settle(() => expect(text()).toContain('Plan assigned'));
    await settle(() => expect(text()).toContain('This is the current plan.'));
    expect(text()).toContain(`Organization ${ORG} now uses example-starter · revision 2.`);
  });

  it('drops the publish notice once a plan is assigned', async () => {
    const app = await screen();
    await openOrg(app);
    await pick('plan-choice', 'New plan');
    await settle(() => byId('plan-field-code'));
    type('plan-field-code', 'example-pilot');
    type('plan-field-label', 'Example pilot');
    type('plan-field-results', '50');
    type('plan-field-ai-credit', '100');
    page.button('Publish revision').click();
    (await app.request('PUT', planUrl('example-pilot'))).flush(
      plan(5, 'example-pilot', 1, 50, 100),
    );
    await settle(() => expect(text()).toContain('No organization is assigned to it yet.'));

    (await send(app)).flush(receipt);
    (await app.request('GET', ASSIGNMENT_URL)).flush(assignment(), {
      headers: { ETag: ASSIGNMENT_ETAG },
    });

    await settle(() => expect(text()).toContain('Plan assigned'));
    expect(text()).not.toContain('New plan published');
    expect(text()).not.toContain('No organization is assigned to it yet.');
  });

  it('changes nothing from a stale read and shows the assignment again', async () => {
    const app = await screen();
    await openOrg(app);

    app.fail(await send(app), 412, 'precondition_failed');

    (await app.request('GET', ASSIGNMENT_URL)).flush(assignment(), {
      headers: { ETag: ASSIGNMENT_ETAG },
    });
    await settle(() => expect(text()).toContain('The assignment changed before your command'));
    await app.expectNoPublish();
  });

  it.each([
    [409, 'plan_usage_unreconciled', 'reconcile the counter'],
    [403, 'forbidden', 'This account may not assign plans.'],
    [404, 'not_found', 'no longer exists'],
  ])('says why %i %s changed nothing', async (status, code, said) => {
    const app = await screen();
    await openOrg(app);

    app.fail(await send(app), status, code);

    await settle(() => expect(text()).toContain(said));
    await app.expectNoPublish();
  });

  it('retries an unanswered change under the same request key', async () => {
    const app = await screen();
    await openOrg(app);
    const first = await sendUnanswered(app);
    await reread(app, assignment(), ASSIGNMENT_ETAG);

    const second = await send(app);

    expect(keyOf(second)).toBe(keyOf(first));
  });

  it('drops the request key once the assignment has moved on', async () => {
    const app = await screen();
    await openOrg(app);
    const first = await sendUnanswered(app);
    await reread(app, MOVED, MOVED_ETAG);

    const second = await send(app);

    expect(keyOf(second)).not.toBe(keyOf(first));
    expect(second.request.headers.get('If-Match')).toBe(MOVED_ETAG);
  });

  it('does not report a resent change that another one has since replaced', async () => {
    const app = await screen();
    await openOrg(app);
    const first = await sendUnanswered(app);
    const second = await send(app);
    expect(keyOf(second)).toBe(keyOf(first));

    second.flush(receipt);
    (await app.request('GET', ASSIGNMENT_URL)).flush(MOVED, { headers: { ETag: MOVED_ETAG } });

    await settle(() => expect(text()).toContain('The assignment changed before your command'));
    expect(text()).not.toContain('Plan assigned');
    expect(text()).not.toContain('now uses');
  });

  it('mints a new request key after an answered refusal', async () => {
    const app = await screen();
    await openOrg(app);
    const first = await send(app);
    app.fail(first, 403, 'sign_in_required');
    await settle(() => expect(text()).toContain('Sign in again to continue'));
    page.button('Cancel').click();
    await settle(() => expect(text()).not.toContain('Sign in again to continue'));

    const second = await send(app);

    expect(keyOf(second)).not.toBe(keyOf(first));
  });

  it('says nothing was read, and offers the read, after the sign-in is cancelled', async () => {
    const app = await screen();
    await pick('assignment-org', ORG.slice(-12));
    app.fail(await app.request('GET', ASSIGNMENT_URL), 403, 'sign_in_required');
    await settle(() => expect(text()).toContain('Sign in again to continue'));

    page.button('Cancel').click();

    await settle(() => expect(document.activeElement).toBe(byId('assignment-read')));
    expect(text()).toContain('Nothing was read: a recent sign-in is needed.');
    expect(text()).not.toContain('Reading the assignment');
    await reread(app, assignment(), ASSIGNMENT_ETAG);
    expect(text()).not.toContain('Nothing was read');
  });

  it.each([
    [200, 'The plan was assigned', 'was assigned example-starter · revision 2.'],
    [409, 'The plan was not assigned', 'was not assigned example-starter · revision 2.'],
    [500, 'The assignment was not confirmed', 'may or may not have been assigned'],
  ])('reports a %i that arrives after the grant ended', async (status, heading, said) => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await screen({ grants: [grant(ORG, { expires_at: inHours(1 / 12) })] });
    await openOrg(app);
    const put = await send(app);
    await vi.advanceTimersByTimeAsync(5 * 60_000);
    await settle(() => expect(text()).toContain('The support grant ended'));

    if (status === 200) put.flush(receipt);
    else app.fail(put, status, status === 409 ? 'plan_usage_unreconciled' : 'internal_error');

    await settle(() => expect(text()).toContain(heading));
    expect(text()).toContain(`Organization ${ORG} ${said}`);
    // Only the outcome stays: nothing that was read, and no further read of the organization.
    expect(text()).not.toContain('2,500');
    expect(text()).not.toContain('example-team · revision 3');
    expect(reads(app)).toEqual([]);
  });

  it('shows no choice once a publish takes the chosen revision out of the catalog', async () => {
    const app = await screen();
    await openOrg(app);
    await pick('assignment-plan', 'example-starter');
    await settle(() => expect(byId<HTMLButtonElement>('assignment-review').disabled).toBe(false));

    page.button('Publish revision').click();
    (await app.request('PUT', planUrl('example-starter'))).flush(
      plan(5, 'example-starter', 3, 1_000, 500_000),
    );

    await settle(() => expect(byId('assignment-plan').textContent).toContain('Choose a plan'));
    expect(byId('assignment-plan').textContent).not.toContain(planId(1));
    expect(byId<HTMLButtonElement>('assignment-review').disabled).toBe(true);
  });

  it.each([
    [
      'an unassigned organization already over the new limits',
      assignment({
        status: 'unassigned',
        id: null,
        plan_revision_id: null,
        plan_code: null,
        plan_revision: null,
        label: null,
        effective_at: null,
        usage: [line('results', null, 1_200), line('ai_credit', null, 0)],
      }),
    ],
    [
      'a change that shrinks one limit and grows another',
      assignment({ usage: [line('results', 10_000, 2_500), line('ai_credit', 100, 0)] }),
    ],
  ])('warns of refused use for %s', async (_case, body) => {
    const app = await screen();
    await openOrg(app, body);

    await review(app, 'example-starter');

    expect(dialog()?.textContent).toContain('Assign this plan?');
    expect(dialog()?.textContent).toContain('new use is refused; there is no overage');
  });

  it('clears the organization when the server says the grant is gone', async () => {
    const app = await screen();
    await openOrg(app);

    app.fail(await send(app), 403, 'no_support_grant');

    await settle(() => expect(text()).toContain('The support grant ended'));
    expect(text()).toContain('You have no other approved support grant');
    expect(text()).not.toContain('No organization data was read.');
    expect(text()).not.toContain('2,500');
    expect(text()).not.toContain('example-team · revision 3');
  });

  it('clears the organization when its grant expires on screen', async () => {
    const app = await screen({
      grants: [grant(ORG, { expires_at: new Date(Date.now() + 1_500).toISOString() })],
    });
    await openOrg(app);
    expect(text()).toContain('2,500');

    await settle(() => expect(text()).toContain('The support grant ended'));
    expect(text()).not.toContain('2,500');
  });

  it('asks for a new sign-in instead of confirming from an old one', async () => {
    const app = await screen();
    await openOrg(app);
    await pick('assignment-plan', 'example-starter');
    await settle(() => expect(byId<HTMLButtonElement>('assignment-review').disabled).toBe(false));

    byId('assignment-review').click();
    (await app.request('GET', SESSION_URL)).flush({ ...sessionBody(), signed_in_recently: false });

    await settle(() => expect(text()).toContain('Sign in again to continue'));
    await app.expectNoPublish();
  });
});
