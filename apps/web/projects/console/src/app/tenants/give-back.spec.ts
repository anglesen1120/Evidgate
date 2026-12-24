import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { type ConsoleUnderTest, page, settle } from '../console.test-support';
import { byId, inHours, text, type } from '../plans/plans.test-support';
import {
  accessGrant,
  arrive,
  focused,
  grantId,
  MINE_URL,
  ORG_A,
  organization,
  relinquishUrl,
  serveMine,
  usageBody,
  usageUrl,
} from './tenants.test-support';

const WITHDRAW = 'Withdraw the request for organization ending …0000000000a1';
const RELINQUISH = 'Relinquish access to organization ending …0000000000a1';

const approved = (): object => accessGrant(1, ORG_A, ['usage:read']);
const requested = (): object =>
  accessGrant(2, ORG_A, ['usage:read'], { state: 'requested', expires_at: inHours(24) });
const revoked = (n: number): object => accessGrant(n, ORG_A, ['usage:read'], { state: 'revoked' });

const notRead = (app: ConsoleUnderTest) => app.http.expectNone(MINE_URL);

async function openWithAccess(): Promise<ConsoleUnderTest> {
  // Giving access back needs no recent sign-in, so it runs on an old one.
  const app = await arrive({
    url: `/tenants/${ORG_A}`,
    grants: [approved()],
    staleSignIn: true,
  });
  (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
  await settle(() => expect(organization()).toContain('1,200 of 5,000'));
  return app;
}

describe('giving support access back', () => {
  provideLayoutTestStubs();

  it('ends an approved grant and clears what it opened before reading the list again', async () => {
    const app = await openWithAccess();
    type('tenants-request-reason', 'Example ticket 42');

    page.labelled(RELINQUISH).click();
    const request = await app.request('POST', relinquishUrl(grantId(1)));
    expect(request.request.body).toBeNull();
    expect(request.request.headers.get('Idempotency-Key')).toBeNull();
    notRead(app);
    request.flush({ id: grantId(1), state: 'revoked' });

    await settle(() => expect(organization()).toContain('The support grant ended'));
    expect(organization()).not.toContain('1,200');
    expect(byId<HTMLTextAreaElement>('tenants-request-reason').value).toBe('');
    await serveMine(app, [revoked(1)]);
    await settle(() => expect(focused()).toContain('Access relinquished'));
  });

  it('withdraws a waiting request', async () => {
    const app = await arrive({ grants: [requested()], staleSignIn: true });
    await settle(() => page.labelled(WITHDRAW));

    page.labelled(WITHDRAW).click();
    await settle(() => expect(page.button('Withdrawing…').disabled).toBe(true));
    (await app.request('POST', relinquishUrl(grantId(2)))).flush({
      id: grantId(2),
      state: 'revoked',
    });
    await serveMine(app, [revoked(2)]);

    await settle(() => expect(focused()).toContain('Request withdrawn'));
    expect(text()).toContain('revoked');
    expect(document.querySelector(`button[aria-label="${WITHDRAW}"]`)).toBeNull();
  });

  it('says a grant had already expired', async () => {
    const app = await arrive({ grants: [approved()] });
    await settle(() => page.labelled(RELINQUISH));

    page.labelled(RELINQUISH).click();
    (await app.request('POST', relinquishUrl(grantId(1)))).flush({
      id: grantId(1),
      state: 'expired',
    });
    await serveMine(app, [accessGrant(1, ORG_A, ['usage:read'], { state: 'expired' })]);

    await settle(() => expect(focused()).toContain('The grant had already expired'));
  });

  it.each([
    [404, 'not_found', 'No such request', 'The server has no such request for this account.'],
    [403, 'forbidden', 'Nothing was changed', 'The server did not accept the command.'],
    [500, 'internal_error', 'The server did not confirm', 'may or may not have ended'],
  ] as const)('reads the list again after %i %s', async (status, code, heading, message) => {
    const app = await arrive({ grants: [approved()] });
    await settle(() => page.labelled(RELINQUISH));

    page.labelled(RELINQUISH).click();
    app.fail(await app.request('POST', relinquishUrl(grantId(1))), status, code);
    await serveMine(app, [approved()]);

    // The banner's heading holds the focus.
    await settle(() => expect(focused()).toBe(heading));
    expect(text()).toContain(message);
    expect(page.labelled(RELINQUISH).disabled).toBe(false);
  });

  it('sends one command when pressed twice', async () => {
    const app = await arrive({ grants: [approved()] });
    await settle(() => page.labelled(RELINQUISH));

    page.labelled(RELINQUISH).click();
    page.labelled(RELINQUISH).click();

    await app.request('POST', relinquishUrl(grantId(1)));
    app.http.expectNone(relinquishUrl(grantId(1)));
  });

  it('offers nothing to give back on a finished request', async () => {
    await arrive({
      grants: [revoked(1), accessGrant(2, ORG_A, ['usage:read'], { expires_at: inHours(-1) })],
    });

    await settle(() => expect(text()).toContain('expired'));
    expect(document.querySelectorAll('ops-tenant-requests li button')).toHaveLength(0);
  });
});
