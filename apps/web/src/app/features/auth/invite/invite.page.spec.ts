// Every answer staging an invitation can get.

import { vi } from 'vitest';

import { apiFailure, linkToken, openLinkPage, restoreAddress } from '../link-page.test-support';
import { InvitePage } from './invite.page';

const TOKEN = linkToken('invite');

describe('InvitePage answers', () => {
  afterEach(() => {
    restoreAddress();
    vi.restoreAllMocks();
  });

  const open = () => openLinkPage(InvitePage, { url: `/en/invite#invite_token=${TOKEN}` });

  async function answering(failure: unknown) {
    const page = await open();
    page.mail.stageInvite.mockRejectedValueOnce(failure);
    await page.view.press();
    return page;
  }

  it('states the rules, then sends a staged invite on to sign-in', async () => {
    const page = await open();
    expect(await page.view.announced()).toContain('email address that was invited');
    expect(await page.view.announced()).toContain('10 minutes');
    await page.view.press();
    expect(page.navigate.mock.calls).toEqual([
      [['/login'], { queryParams: { reason: 'invite' }, replaceUrl: true }],
    ]);
    expect(page.session.reauth).not.toHaveBeenCalled();
  });

  it.each(['rate_limited', 'unavailable'] as const)(
    'does not ask for Continue while only the retry panel is offered (%s)',
    async (kind) => {
      const prompt = 'After you press Continue';
      const page = await open();
      expect(await page.view.text()).toContain(prompt);
      page.mail.stageInvite.mockRejectedValueOnce(apiFailure(kind));
      await page.view.press();
      expect(await page.view.retryPanel()).not.toBeNull();
      expect(await page.view.text()).not.toContain(prompt);
    },
  );

  it('ends the link on 422', async () => {
    const page = await answering(apiFailure('validation', { status: 422 }));
    expect(await page.view.heading()).toBe('This link is not valid');
    expect(await page.view.announced()).toContain('This link is not valid');
    expect(await page.view.toSignIn()).not.toBeNull();
    expect(await page.view.submit()).toBeNull();
    expect(page.navigate).not.toHaveBeenCalled();
    await (await page.view.locale())?.click();
    expect(page.replace.mock.calls).toEqual([['/vi/invite']]);
  });

  it('waits out a 429 before the same invite can be sent again', async () => {
    const page = await answering(apiFailure('rate_limited', { retryAfterSeconds: 30 }));
    expect(await page.view.submit()).toBeNull();
    expect(await (await page.view.retry())?.getProperty('disabled')).toBe(true);
    expect(await page.view.announced()).toBe('Too many attempts. Wait, then try again.');
    expect(page.mail.stageInvite).toHaveBeenCalledOnce();
  });

  it('sends the same invite again after a 503', async () => {
    const page = await answering(apiFailure('unavailable', { status: 503 }));
    expect(await page.view.announced()).toContain('cannot be processed right now');
    await (await page.view.retry())?.click();
    expect(page.mail.stageInvite.mock.calls).toEqual([[TOKEN], [TOKEN]]);
  });

  it('keeps the invite usable after another failure', async () => {
    const page = await answering(apiFailure('unexpected', { status: 500 }));
    expect(await page.view.announced()).toBe('Could not continue. Try again.');
    await page.view.press();
    expect(page.mail.stageInvite.mock.calls).toEqual([[TOKEN], [TOKEN]]);
    expect(page.navigate).toHaveBeenCalledOnce();
  });
});
