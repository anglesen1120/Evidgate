// Every answer the sign-in link can get.

import { vi } from 'vitest';

import { apiFailure, linkToken, openLinkPage, restoreAddress } from '../link-page.test-support';
import { MagicLinkPage } from './magic-link.page';

const TOKEN = linkToken('magic');

describe('MagicLinkPage answers', () => {
  afterEach(() => {
    restoreAddress();
    vi.restoreAllMocks();
  });

  const open = () => openLinkPage(MagicLinkPage, { url: `/en/sign-in/magic#t=${TOKEN}` });

  async function answering(failure: unknown) {
    const page = await open();
    page.mail.verifyLink.mockRejectedValueOnce(failure);
    await page.view.press();
    return page;
  }

  it('hands an accepted link to the callback with a fixed return target', async () => {
    const page = await open();
    await page.view.press();
    expect(page.session.reauth).toHaveBeenCalledOnce();
    expect(page.navigate.mock.calls).toEqual([
      [['/auth/callback'], { queryParams: { returnUrl: '/' }, replaceUrl: true }],
    ]);
    expect(await page.view.text()).toContain('Signed in. Taking you to your workspace…');
    expect(await page.view.announced()).toBe('Signed in. Taking you to your workspace…');
    expect(await page.view.submit()).toBeNull();
  });

  it.each(['rate_limited', 'unavailable'] as const)(
    'does not ask for a press while only the retry panel is offered (%s)',
    async (kind) => {
      const prompt = 'Press the button to sign in with this link.';
      const page = await open();
      expect(await page.view.text()).toContain(prompt);
      page.mail.verifyLink.mockRejectedValueOnce(apiFailure(kind));
      await page.view.press();
      expect(await page.view.retryPanel()).not.toBeNull();
      expect(await page.view.text()).not.toContain(prompt);
    },
  );

  it.each([
    {
      answer: '401',
      failure: apiFailure('unauthenticated'),
      heading: 'This link cannot be used',
      link: 'newLink',
    },
    {
      answer: '403 account_disabled',
      failure: apiFailure('forbidden', { code: 'account_disabled' }),
      heading: 'Your account is disabled',
      link: 'toSignIn',
    },
    {
      answer: '403 no_membership',
      failure: apiFailure('forbidden', { code: 'no_membership' }),
      heading: 'You cannot sign in this way',
      link: 'toSignIn',
    },
  ] as const)('ends the link on $answer', async ({ failure, heading, link }) => {
    const page = await answering(failure);
    expect(await page.view.heading()).toBe(heading);
    expect(await page.view.announced()).toContain(heading);
    expect(await page.view[link]()).not.toBeNull();
    expect(await page.view.submit()).toBeNull();
    expect(page.navigate).not.toHaveBeenCalled();
    expect(page.session.reauth).not.toHaveBeenCalled();

    // A refused link is no longer carried into the other language.
    await (await page.view.locale())?.click();
    expect(page.replace.mock.calls).toEqual([['/vi/sign-in/magic']]);
  });

  it('waits out a 429 before the same link can be sent again', async () => {
    const page = await answering(apiFailure('rate_limited', { retryAfterSeconds: 30 }));
    expect(await page.view.submit()).toBeNull();
    expect(await (await page.view.retry())?.getProperty('disabled')).toBe(true);
    expect(await (await page.view.retryPanel())?.text()).toContain('30');
    expect(await page.view.announced()).toBe('Too many attempts. Wait, then try again.');
    expect(page.mail.verifyLink).toHaveBeenCalledOnce();
  });

  it.each([
    { kind: 'rate_limited', announced: 'Too many attempts' },
    { kind: 'unavailable', announced: 'not available right now' },
  ] as const)('sends the same link again after $kind', async ({ kind, announced }) => {
    const page = await answering(apiFailure(kind));
    expect(await page.view.announced()).toContain(announced);
    await (await page.view.retry())?.click();
    expect(page.mail.verifyLink.mock.calls).toEqual([[TOKEN], [TOKEN]]);
    expect(page.navigate).toHaveBeenCalledOnce();
  });

  it.each([
    { answer: 'a server error', failure: apiFailure('unexpected', { status: 500 }) },
    { answer: 'another 403', failure: apiFailure('forbidden') },
    { answer: 'no response', failure: apiFailure('network') },
  ])('keeps the link usable after $answer', async ({ failure }) => {
    const page = await answering(failure);
    expect(await page.view.heading()).toBe('Confirm sign-in');
    expect(await page.view.announced()).toContain('Sign-in did not finish');
    expect(await page.view.newLink()).not.toBeNull();
    await page.view.press();
    expect(page.mail.verifyLink.mock.calls).toEqual([[TOKEN], [TOKEN]]);
  });
});
