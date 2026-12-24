import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { type ConsoleUnderTest, must, page, settle } from '../console.test-support';
import { GRANT_POLL_MS } from './grants.store';
import { byId, inHours, text, type } from '../plans/plans.test-support';
import {
  accessGrant,
  arrive,
  focused,
  MINE_URL,
  ORG_A,
  ORG_B,
  organization,
  PROJECT,
  projectsUrl,
  serveMine,
  tenantReads,
  usageBody,
  usageLine,
  usageUrl,
} from './tenants.test-support';

const badge = (): string =>
  [...document.querySelectorAll('[data-support-grant], [data-org-access]')]
    .map((element) => element.textContent ?? '')
    .join(' ');

const open = (grants: readonly object[]): Promise<ConsoleUnderTest> =>
  arrive({ url: `/tenants/${ORG_A}`, grants });

describe('one organization on the tenants screen', () => {
  provideLayoutTestStubs();
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('reads nothing without a grant, and offers to ask for usage access', async () => {
    const app = await open([
      accessGrant(1, ORG_B, ['usage:read']),
      accessGrant(2, ORG_A, ['usage:read'], { expires_at: inHours(-1) }),
    ]);

    await settle(() => expect(organization()).toContain('No figure was read.'));
    expect(organization()).toContain('No approved support grant covers organization');
    expect(tenantReads(app)).toEqual([]);

    page.button('Request usage access').click();

    // A usage request names no project, so the form asks for none.
    await settle(() => expect(document.querySelector('#tenants-request-projects')).toBeNull());
    await settle(() => expect(document.activeElement?.id).toBe('tenants-request-org'));
    expect(byId<HTMLInputElement>('tenants-request-org').value).toBe(ORG_A);
  });

  it('waits for an administrator and reads nothing while the request is open', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'], { state: 'requested' })]);

    await settle(() => expect(organization()).toContain('Waiting for the administrator'));
    expect(organization()).toContain('is in state requested');
    expect(tenantReads(app)).toEqual([]);

    page.button('Check again').click();
    await serveMine(app, [accessGrant(1, ORG_A, ['usage:read'])]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());

    // The button left with the banner, so the organization's heading takes the focus.
    await settle(() => expect(focused()).toBe('Organization …0000000000a1'));
  });

  it('takes the figures and the badge off the screen when the session is lost', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
    await settle(() => expect(organization()).toContain('1,200 of 5,000'));
    type('tenants-request-reason', 'Example ticket 42');

    page.button('Check again').click();
    app.fail(await app.request('GET', MINE_URL), 401, 'unauthenticated');

    await settle(() => expect(document.querySelector('ops-tenant-organization')).toBeNull());
    expect(document.querySelector('#tenants-request-reason')).toBeNull();
    expect(text()).not.toContain('1,200');
    expect(badge()).toBe('');
  });

  it('shows usage under a usage grant, telling unavailable, zero and a plan ceiling apart', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);

    (await app.request('GET', usageUrl(ORG_A))).flush(
      usageBody([
        usageLine({ metric: 'evidence.results', limit_source: 'plan' }),
        usageLine({ metric: 'ai.credit', used: 0, limit: 500 }),
        usageLine({
          metric: 'storage.bytes',
          used: 410,
          limit: 500,
          warned_at: '2030-01-11T09:00:00Z',
        }),
        usageLine({
          metric: 'api.calls',
          used: 500,
          limit: 500,
          blocked_at: '2030-01-12T09:00:00Z',
        }),
        usageLine({ metric: 'seats', used: 3, limit: null }),
        usageLine({ metric: 'runs', used: null, unavailable_reason: 'meter_unreadable' }),
      ]),
    );

    await settle(() => expect(organization()).toContain('Period 2030-01'));
    const lines = [...document.querySelectorAll('ops-tenant-organization dd')].map((line) =>
      (line.textContent ?? '').trim(),
    );
    expect(lines).toEqual([
      '1,200 of 5,000 · plan ceiling · no warning',
      '0 of 500 · no warning',
      '410 of 500 · warned 1/11/2030',
      '500 of 500 · blocked 1/12/2030',
      '3 · no limit · no warning',
      'Unavailable (not zero)',
    ]);
    expect(organization()).not.toContain('meter_unreadable');
    expect(organization()).not.toContain('Projects covered by the grant');
    expect(tenantReads(app)).toEqual([]);
  });

  it('reads projects under a project grant and no usage, which that scope does not cover', async () => {
    const app = await open([accessGrant(1, ORG_A, ['project:read'])]);

    (await app.request('GET', projectsUrl(ORG_A))).flush({
      items: [{ id: PROJECT, name: 'example-project', status: 'active', slug: 'not-shown' }],
      next_cursor: null,
    });

    await settle(() => expect(organization()).toContain('example-project'));
    expect(organization()).not.toContain('not-shown');
    expect(organization()).toContain('Needs a support grant with the usage:read scope.');
    expect(organization()).toContain('Support access until');
    expect(tenantReads(app)).toEqual([]);
  });

  it('clears everything when the grant ends while the organization is open', async () => {
    const app = await open([
      accessGrant(1, ORG_A, ['usage:read'], {
        expires_at: new Date(Date.now() + 1500).toISOString(),
      }),
    ]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
    await settle(() => expect(organization()).toContain('1,200 of 5,000'));
    type('tenants-request-reason', 'Example ticket 42');

    await settle(() => expect(organization()).toContain('The support grant ended'));

    expect(organization()).not.toContain('1,200');
    expect(badge()).toBe('');
    expect(byId<HTMLTextAreaElement>('tenants-request-reason').value).toBe('');
    await settle(() => expect(focused()).toContain('The support grant ended'));
  });

  it('believes the server when it says the grant already ended', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);

    app.fail(await app.request('GET', usageUrl(ORG_A)), 403, 'support_grant_expired');
    // The list still says approved; the refusal stands over it.
    await serveMine(app, [accessGrant(1, ORG_A, ['usage:read'])]);

    await settle(() => expect(organization()).toContain('The support grant ended'));
    expect(tenantReads(app)).toEqual([]);
  });

  it('shows a failed usage read as a failure and reads it again when asked', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);

    app.fail(await app.request('GET', usageUrl(ORG_A)), 503, 'temporarily_unavailable');
    await settle(() => page.button('Try again'));
    expect(organization()).not.toContain('Period');

    page.button('Try again').click();
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
    await settle(() => expect(organization()).toContain('1,200 of 5,000'));
  });

  it('says on both cards that staff reads are switched off, and offers no retry', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read', 'project:read'])]);

    app.fail(await app.request('GET', usageUrl(ORG_A)), 403, 'operator_data_off');
    app.fail(await app.request('GET', projectsUrl(ORG_A)), 403, 'operator_data_off');

    const notice = 'switched off on this deployment, so this is not available.';
    await settle(() => expect(organization().split(notice)).toHaveLength(3));
    expect(organization()).not.toContain('may not open or change');
    expect(organization()).not.toContain('Try again');
  });

  it('focuses the heading again when the same organization is opened from the list', async () => {
    const app = await open([]);
    const heading = 'Organization …0000000000a1';
    await settle(() => expect(focused()).toBe(heading));

    await app.router.navigateByUrl('/tenants');
    await settle(() => expect(organization()).toContain('No organization selected'));
    await app.router.navigateByUrl(`/tenants/${ORG_A}`);
    await serveMine(app, []);

    await settle(() => expect(focused()).toBe(heading));
  });

  it('puts the focus on the usage panel once a retry leaves no button to hold it', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);
    app.fail(await app.request('GET', usageUrl(ORG_A)), 503, 'temporarily_unavailable');
    await settle(() => page.button('Try again'));

    page.button('Try again').focus();
    page.button('Try again').click();
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());

    await settle(() => expect(organization()).toContain('1,200 of 5,000'));
    expect(focused()).toBe('Organization-wide usage');
  });

  it('keeps the focus on the organization when a poll ends the waiting', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const waiting = accessGrant(1, ORG_A, ['usage:read'], { state: 'requested' });
    const app = await open([waiting]);
    await settle(() => expect(organization()).toContain('Waiting for the administrator'));
    // The banner's own button, not the one above the list.
    must(
      [...document.querySelectorAll<HTMLButtonElement>('ops-tenant-organization button')].find(
        (each) => each.textContent?.trim() === 'Check again',
      ),
      'the waiting banner button',
    ).focus();

    await vi.advanceTimersByTimeAsync(GRANT_POLL_MS);
    await serveMine(app, [accessGrant(1, ORG_A, ['usage:read'])]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());

    await settle(() => expect(focused()).toBe('Organization …0000000000a1'));
    vi.useRealTimers();
  });

  it('leaves for settings from a panel the account may not read', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);
    app.fail(await app.request('GET', usageUrl(ORG_A)), 403, 'forbidden');
    await settle(() => page.button('Back to settings'));

    page.button('Back to settings').click();

    await settle(() => expect(app.router.url).toBe('/settings'));
  });

  it('leaves for settings when the requests may not be read', async () => {
    const app = await arrive();
    await settle(() => page.button('Check again'));
    page.button('Check again').click();
    app.fail(await app.request('GET', MINE_URL), 403, 'forbidden');
    await settle(() => page.button('Back to settings'));

    page.button('Back to settings').click();

    await settle(() => expect(app.router.url).toBe('/settings'));
  });

  it('drops the figures and the badge before it reads anything about another organization', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
    await settle(() => expect(organization()).toContain('1,200 of 5,000'));

    await app.router.navigateByUrl(`/tenants/${ORG_B}`);

    // The grants are still unanswered, so nothing about the new organization was read yet.
    await settle(() => expect(organization()).toContain('Organization …0000000000b2'));
    expect(organization()).not.toContain('1,200');
    expect(badge()).toBe('');
    expect(tenantReads(app)).toEqual([]);
  });

  it('drops the answer for the organization left behind', async () => {
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);
    const late = await app.request('GET', usageUrl(ORG_A));
    type('tenants-request-reason', 'Example ticket 42');

    await app.router.navigateByUrl(`/tenants/${ORG_B}`);
    // The form is already empty while the new organization's grants are still unread.
    await settle(() => expect(byId<HTMLTextAreaElement>('tenants-request-reason').value).toBe(''));
    await serveMine(app, [accessGrant(1, ORG_A, ['usage:read'])]);
    await settle(() => expect(organization()).toContain('Organization …0000000000b2'));
    late.flush(usageBody([usageLine({ used: 4321 })]));

    await settle(() => expect(organization()).toContain('No figure was read.'));
    expect(text()).not.toContain('4,321');
    expect(badge()).toBe('');
    expect(tenantReads(app)).toEqual([]);
  });

  it('keeps the organization, the reason and grant ids out of the query, storage and console', async () => {
    const output = (['log', 'info', 'warn', 'error', 'debug'] as const).map((level) =>
      vi.spyOn(console, level),
    );
    const app = await open([accessGrant(1, ORG_A, ['usage:read'])]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
    await settle(() => expect(organization()).toContain('1,200 of 5,000'));
    type('tenants-request-reason', 'Example ticket 42');

    expect(app.router.url).toBe(`/tenants/${ORG_A}`);
    const stored = JSON.stringify([localStorage, sessionStorage]);
    const printed = JSON.stringify(output.flatMap((spy) => spy.mock.calls));
    for (const secret of [ORG_A, 'Example ticket 42', '00000000e001']) {
      expect(stored).not.toContain(secret);
      expect(printed).not.toContain(secret);
    }
  });
});
