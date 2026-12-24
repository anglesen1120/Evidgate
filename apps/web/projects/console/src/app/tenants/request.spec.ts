import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { type ConsoleUnderTest, must, page, settle } from '../console.test-support';
import { byId, inHours, keyOf, text, type } from '../plans/plans.test-support';
import { GRANT_POLL_MS, GRANT_POLLS } from './grants.store';
import {
  accessGrant,
  arrive,
  fill,
  filed,
  posted,
  send,
  tick,
  value,
  waiting,
  local,
  FILE_URL,
  focused,
  grantId,
  MINE_URL,
  ORG_A,
  ORG_B,
  organization,
  PROJECT,
  relinquishUrl,
  serveMine,
  tenantReads,
  usageBody,
  usageUrl,
} from './tenants.test-support';

describe('asking for support access', () => {
  provideLayoutTestStubs();
  afterEach(() => {
    vi.useRealTimers();
  });

  it('sends the project scope with each project once', async () => {
    const app = await arrive();
    await fill(app);

    send();

    const request = await posted(app);
    expect(request.request.body).toEqual({
      org_id: ORG_A,
      scopes: ['project:read'],
      project_ids: [PROJECT],
      reason: 'Example ticket 42',
      expires_at: expect.stringMatching(/^\d{4}-\d\d-\d\dT\d\d:\d\d:00\.000Z$/) as string,
    });
    expect(keyOf(request)).not.toBeNull();
  });

  it('names no project for a usage request', async () => {
    const app = await arrive();
    await fill(app);
    tick('usage');
    tick('project');
    await settle(() => expect(document.querySelector('#tenants-request-projects')).toBeNull());

    send();

    expect((await posted(app)).request.body).toMatchObject({
      scopes: ['usage:read'],
      project_ids: [],
    });
  });

  it('needs projects for a plan change request', async () => {
    const app = await arrive();
    await settle(() => byId('tenants-request-org'));
    type('tenants-request-org', ORG_A);
    type('tenants-request-reason', 'Example ticket 42');
    tick('billing');
    tick('project');

    send();
    await settle(() => expect(text()).toContain('Enter at least one project id.'));
    app.http.expectNone(FILE_URL);

    type('tenants-request-projects', PROJECT);
    send();
    expect((await posted(app)).request.body).toMatchObject({
      scopes: ['billing:write'],
      project_ids: [PROJECT],
    });
  });

  it('marks what is missing and sends nothing', async () => {
    const app = await arrive();
    await settle(() => byId('tenants-request-org'));
    tick('project');

    send();

    await settle(() => expect(text()).toContain('Choose at least one scope.'));
    expect(text()).toContain('Enter the organization id.');
    expect(text()).toContain('Write why you need access.');
    await settle(() => expect(document.activeElement?.id).toBe('tenants-request-errors'));
    app.http.expectNone(FILE_URL);
  });

  it('allows 72 hours and nothing longer', async () => {
    const app = await arrive();
    await fill(app);
    type('tenants-request-expires', local(73));

    send();
    await settle(() => expect(text()).toContain('Access can last at most 72 hours.'));
    app.http.expectNone(FILE_URL);

    type('tenants-request-expires', local(72));
    send();
    await posted(app);
  });

  it('files once when the button is pressed twice', async () => {
    const app = await arrive();
    await fill(app);

    send();
    send();

    await posted(app);
    app.http.expectNone(FILE_URL);
  });

  it('keeps the key while unanswered, and takes a new one after a refusal', async () => {
    const app = await arrive();
    await fill(app);
    send();
    const first = await posted(app);

    app.fail(first, 500, 'internal_error');
    await serveMine(app, []);
    await settle(() => expect(text()).toContain('may or may not have been filed'));
    send();
    const second = await posted(app);
    expect(keyOf(second)).toBe(keyOf(first));

    app.fail(second, 409, 'too_many_open_requests');
    await serveMine(app, []);
    await settle(() => expect(text()).toContain('too many open requests already'));
    await settle(() =>
      expect(document.activeElement?.textContent).toContain('The request was not confirmed'),
    );
    send();
    expect(keyOf(await posted(app))).not.toBe(keyOf(first));
  });

  it.each([
    [422, 'secret_value_detected', [], 'tenants-request-reason', 'looks like a credential'],
    [422, 'grant_window_too_long', [], 'tenants-request-expires', 'at most 72 hours'],
    [422, 'grant_window_invalid', [], 'tenants-request-expires', 'did not accept this end time'],
    [422, 'scope_not_allowed', [], 'tenants-request-scopes', 'does not allow one of these scopes'],
    [
      422,
      'request_invalid',
      [{ path: '/project_ids', reason: 'invalid' }],
      'tenants-request-projects',
      'did not accept these project ids',
    ],
    [
      422,
      'request_invalid',
      [{ path: '/org_id', reason: 'invalid' }],
      'tenants-request-org',
      'did not accept this organization id',
    ],
  ] as const)('marks the field for %i %s and keeps what was typed', async (...refusal) => {
    const [status, code, details, field, message] = refusal;
    const app = await arrive();
    await fill(app);
    send();

    app.fail(await posted(app), status, code, [...details]);

    await settle(() => expect(text()).toContain(message));
    await settle(() => expect(document.activeElement?.id).toBe('tenants-request-errors'));
    const summary = byId('tenants-request-errors');
    expect(summary.querySelector(`a[href$="#${field}"]`) ?? byId(field)).not.toBeNull();
    expect(value('tenants-request-reason')).toBe('Example ticket 42');
  });

  it.each([
    [404, 'not_found', 'No such organization or project was found.'],
    [409, 'idempotency_conflict', 'already used for a different request'],
    [403, 'forbidden', 'The server did not accept the request.'],
  ] as const)('says what %i %s means', async (status, code, message) => {
    const app = await arrive();
    await fill(app);
    send();

    app.fail(await posted(app), status, code);
    await serveMine(app, []);

    await settle(() => expect(text()).toContain(message));
    await settle(() => expect(focused()).toContain('The request was not confirmed'));
    expect(value('tenants-request-reason')).toBe('Example ticket 42');
  });

  it('follows a filed request from waiting to approved by itself', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await arrive({ url: `/tenants/${ORG_A}` });
    await fill(app);
    tick('usage');
    tick('project');
    send();

    (await posted(app)).flush(filed());
    await serveMine(app, [accessGrant(9, ORG_A, ['usage:read'], { state: 'requested' })]);
    await settle(() => expect(organization()).toContain('Waiting for the administrator'));
    expect(text()).toContain('An administrator of that organization must approve');
    await settle(() => expect(focused()).toContain('Request filed'));
    expect(value('tenants-request-reason')).toBe('');

    await vi.advanceTimersByTimeAsync(GRANT_POLL_MS);
    await serveMine(app, [accessGrant(9, ORG_A, ['usage:read'])]);
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());

    await settle(() => expect(organization()).toContain('1,200 of 5,000'));
    // The notice asked for an approval that has happened; its focus moves to the organization.
    expect(text()).not.toContain('Request filed');
    await settle(() => expect(focused()).toBe('Organization …0000000000a1'));
  });

  it('drops the filed notice once the request is withdrawn', async () => {
    const app = await arrive();
    await fill(app);
    send();
    (await posted(app)).flush(filed());
    await serveMine(app, [waiting()]);
    const withdraw = 'Withdraw the request for organization ending …0000000000a1';
    await settle(() => page.labelled(withdraw));
    expect(text()).toContain('Request filed');

    page.labelled(withdraw).click();
    (await app.request('POST', relinquishUrl(grantId(9)))).flush({
      id: grantId(9),
      state: 'revoked',
    });
    await serveMine(app, [accessGrant(9, ORG_A, ['project:read'], { state: 'revoked' })]);

    await settle(() => expect(focused()).toBe('Request withdrawn'));
    expect(text()).not.toContain('Request filed');
  });

  it('moves the focus to my requests when the notice it was on is decided', async () => {
    const app = await arrive();
    await fill(app);
    send();
    (await posted(app)).flush(filed());
    await serveMine(app, [waiting()]);
    await settle(() => expect(focused()).toContain('Request filed'));

    page.button('Check again').click();
    await serveMine(app, [accessGrant(9, ORG_A, ['project:read'])]);

    await settle(() => expect(focused()).toBe('My requests'));
    expect(text()).not.toContain('Request filed');
  });

  it('drops the filed notice when another organization is opened', async () => {
    const app = await arrive();
    await fill(app);
    send();
    (await posted(app)).flush(filed());
    await serveMine(app, [waiting()]);
    await settle(() => expect(text()).toContain('Request filed'));

    await app.router.navigateByUrl(`/tenants/${ORG_B}`);

    await settle(() => expect(text()).not.toContain('Request filed'));
  });

  it('stops checking after its last read and says so', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await arrive({ url: `/tenants/${ORG_A}` });
    await fill(app);
    send();
    (await posted(app)).flush(filed());
    await serveMine(app, [waiting()]);

    for (let read = 0; read < GRANT_POLLS; read += 1) {
      await vi.advanceTimersByTimeAsync(GRANT_POLL_MS);
      await serveMine(app, [waiting()]);
    }

    await settle(() => expect(text()).toContain('This screen stopped checking by itself.'));
    await vi.advanceTimersByTimeAsync(GRANT_POLL_MS * 3);
    app.http.expectNone(MINE_URL);

    must(
      [...document.querySelectorAll<HTMLButtonElement>('ops-tenant-organization button')].find(
        (button) => button.textContent?.trim() === 'Check again',
      ),
      'Check again',
    ).click();
    await serveMine(app, [waiting()]);
    await settle(() => expect(text()).not.toContain('This screen stopped checking by itself.'));
  });

  /** Every read the screen makes by itself for one request, answered with `rows`. */
  const exhaust = async (app: ConsoleUnderTest, rows: readonly object[]): Promise<void> => {
    for (let read = 0; read < GRANT_POLLS; read += 1) {
      await vi.advanceTimersByTimeAsync(GRANT_POLL_MS);
      await serveMine(app, rows);
    }
  };

  const STOPPED = 'This screen stopped checking by itself.';

  it('does not say it stopped checking for a request that was approved', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await arrive();
    await fill(app);
    send();
    (await posted(app)).flush(filed());
    await serveMine(app, [waiting()]);

    await exhaust(app, [accessGrant(9, ORG_A, ['project:read'])]);
    await vi.advanceTimersByTimeAsync(GRANT_POLL_MS * 3);

    app.http.expectNone(MINE_URL);
    expect(text()).not.toContain(STOPPED);
  });

  it.each(['withdrawn', 'expired'])(
    'stops saying it stopped checking once the request is %s',
    async (how) => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
      const app = await arrive();
      await fill(app);
      send();
      (await posted(app)).flush(filed());
      const rows = [
        accessGrant(9, ORG_A, ['project:read'], { state: 'requested', expires_at: inHours(0.2) }),
      ];
      await serveMine(app, rows);
      await exhaust(app, rows);
      await settle(() => expect(text()).toContain(STOPPED));

      if (how === 'withdrawn') {
        page.labelled('Withdraw the request for organization ending …0000000000a1').click();
        (await app.request('POST', relinquishUrl(grantId(9)))).flush({
          id: grantId(9),
          state: 'revoked',
        });
      } else await vi.advanceTimersByTimeAsync(8 * 60_000);

      await settle(() => expect(text()).not.toContain(STOPPED));
    },
  );

  it('shows an asked-for check as busy, and says when it was answered', async () => {
    const app = await arrive({ grants: [waiting()] });
    await settle(() => page.button('Check again'));
    const checked = () => document.querySelector('ops-tenant-requests [role="status"]');
    expect(checked()?.textContent?.trim()).toBe('');

    page.button('Check again').click();
    await settle(() => expect(page.button('Checking…').getAttribute('aria-disabled')).toBe('true'));
    page.button('Checking…').click();
    // Nothing changed, and the operator is still told the list was read.
    await serveMine(app, [waiting()]);

    await settle(() => expect(checked()?.textContent).toContain('Checked at'));
    expect(page.button('Check again').getAttribute('aria-disabled')).toBeNull();
    app.http.expectNone(MINE_URL);
  });

  it('does not say a check was answered when the list could not be read', async () => {
    const app = await arrive({ grants: [waiting()] });
    await settle(() => page.button('Check again'));

    page.button('Check again').click();
    app.fail(await app.request('GET', MINE_URL), 503, 'temporarily_unavailable');

    await settle(() => page.button('Try again'));
    expect(text()).not.toContain('Checked at');
  });

  it('stops checking once the screen is left', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await arrive();
    await fill(app);
    send();
    (await posted(app)).flush(filed());
    await serveMine(app, [waiting()]);
    await settle(() => expect(page.text()).toContain('requested'));

    await app.router.navigateByUrl('/plans');
    app.http.match(() => true);
    await vi.advanceTimersByTimeAsync(GRANT_POLL_MS * 3);

    app.http.expectNone(MINE_URL);
    expect(tenantReads(app)).toEqual([]);
  });
});
