// What both mailed-link pages promise: nothing is posted until a press, one press posts once, a
// signed-in visitor keeps the link unused, and the token stays off the router and storage.

import type { Type } from '@angular/core';
import { vi } from 'vitest';

import { InvitePage } from './invite/invite.page';
import {
  apiFailure,
  linkToken,
  openLinkPage,
  restoreAddress,
  SIGNED_IN_EMAIL,
} from './link-page.test-support';
import { MagicLinkPage } from './magic-link/magic-link.page';

interface PageCase {
  readonly name: string;
  readonly page: Type<unknown>;
  readonly path: string;
  readonly fragment: string;
  readonly send: 'verifyLink' | 'stageInvite';
  readonly heading: string;
  readonly noneHeading: string;
  readonly malformedHeading: string;
}

const PAGES: readonly PageCase[] = [
  {
    name: 'magic link',
    page: MagicLinkPage,
    path: '/sign-in/magic',
    fragment: 't',
    send: 'verifyLink',
    heading: 'Confirm sign-in',
    noneHeading: 'No sign-in link here',
    malformedHeading: 'This link is incomplete',
  },
  {
    name: 'invite',
    page: InvitePage,
    path: '/invite',
    fragment: 'invite_token',
    send: 'stageInvite',
    heading: 'Your invitation',
    noneHeading: 'No invitation here',
    malformedHeading: 'This invite link is incomplete',
  },
];

describe.each(PAGES)('the $name page', (c) => {
  const token = linkToken('first');
  const address = (value: string) => `/en${c.path}#${c.fragment}=${value}`;

  afterEach(() => {
    restoreAddress();
    vi.restoreAllMocks();
  });

  const open = (session?: 'anonymous' | 'authenticated' | 'unavailable', url = address(token)) =>
    openLinkPage(c.page, session === undefined ? { url } : { url, session });

  it('posts nothing on load and shows no token', async () => {
    const page = await open();
    expect(await page.view.heading()).toBe(c.heading);
    expect(await page.view.submit()).not.toBeNull();
    expect(page.mail[c.send]).not.toHaveBeenCalled();
    expect(page.root.innerHTML).not.toContain(token);
    expect(window.location.hash).toBe('');
  });

  it('posts the token once for one press and keeps focus on the heading', async () => {
    const page = await open();
    page.mail[c.send].mockReturnValue(new Promise(() => undefined));
    await page.view.press();
    expect(page.mail[c.send].mock.calls).toEqual([[token]]);
    expect(await page.view.headingFocused()).toBe(true);
    const busy = await page.view.submit();
    expect(await busy?.getProperty('disabled')).toBe(true);
    expect(await busy?.getAttribute('aria-busy')).toBe('true');
    expect(await (await page.view.locale())?.getProperty('disabled')).toBe(true);
  });

  it('posts once for a double press', async () => {
    const page = await open();
    page.mail[c.send].mockReturnValue(new Promise(() => undefined));
    expect(await page.view.submit()).not.toBeNull();
    // Two native clicks with no render between them: the button is not yet disabled.
    const button = page.root.querySelector<HTMLButtonElement>('button.submit');
    button?.click();
    button?.click();
    await page.fixture.whenStable();
    expect(page.mail[c.send]).toHaveBeenCalledOnce();
  });

  it('says no link is here when opened without a fragment', async () => {
    const page = await open('anonymous', `/en${c.path}`);
    expect(await page.view.heading()).toBe(c.noneHeading);
    expect(await page.view.submit()).toBeNull();
    expect(page.session.bootstrap).not.toHaveBeenCalled();
    expect(page.mail[c.send]).not.toHaveBeenCalled();
  });

  it('says the link is incomplete for a fragment that is not a token', async () => {
    const page = await open('anonymous', `/en${c.path}#${c.fragment}=%3Cscript%3E`);
    expect(await page.view.heading()).toBe(c.malformedHeading);
    expect(await page.view.submit()).toBeNull();
    expect(await page.view.announced()).not.toBe('');
    expect(page.mail[c.send]).not.toHaveBeenCalled();
  });

  it('offers no submit while the session cannot be read, then does after a retry', async () => {
    const page = await open('unavailable');
    expect(await page.view.submit()).toBeNull();
    expect(await page.view.retryPanel()).not.toBeNull();
    const unchecked = 'Your session could not be checked. Retry to continue.';
    expect(await page.view.announced()).toBe(unchecked);
    expect(page.mail[c.send]).not.toHaveBeenCalled();

    await (await page.view.retry())?.click();
    expect(await page.view.announced()).toBe(unchecked);

    page.becomes('anonymous');
    await (await page.view.retry())?.click();
    expect(page.session.reload).toHaveBeenCalledTimes(2);
    expect(await page.view.submit()).not.toBeNull();
    expect(await page.view.headingFocused()).toBe(true);
    expect(page.mail[c.send]).not.toHaveBeenCalled();
  });

  it('tells a signed-in visitor who they are and leaves the link alone', async () => {
    const page = await open('authenticated');
    expect(await page.view.submit()).toBeNull();
    expect(await page.view.text()).toContain(SIGNED_IN_EMAIL);
    expect(await page.view.announced()).toContain(SIGNED_IN_EMAIL);
    await (await page.view.continueButton())?.click();
    expect(page.navigateByUrl).toHaveBeenCalledWith('/', { replaceUrl: true });
    expect(page.mail[c.send]).not.toHaveBeenCalled();
    expect(page.mail.endServerSession).not.toHaveBeenCalled();
  });

  it('still says someone is signed in when the address cannot be read', async () => {
    const page = await open('authenticated', `/en${c.path}`);
    page.identity.getMyProfile.mockRejectedValue(apiFailure('unavailable'));
    page.arrive(address(token));
    await page.fixture.whenStable();
    expect(await page.view.announced()).toBe('You are already signed in on this browser.');
  });

  it('is ready to use the link after sign-out', async () => {
    const page = await open('authenticated');
    page.becomes('anonymous');
    await (await page.view.signOut())?.click();
    expect(page.mail.endServerSession).toHaveBeenCalledOnce();
    expect(await page.view.submit()).not.toBeNull();
    expect(page.mail[c.send]).not.toHaveBeenCalled();
  });

  it('stays signed in and says so when sign-out fails', async () => {
    const page = await open('authenticated');
    page.mail.endServerSession.mockRejectedValue(apiFailure('unexpected', { status: 500 }));
    await (await page.view.signOut())?.click();
    expect(await page.view.announced()).toContain('You are still signed in');
    expect(await (await page.view.signOut())?.getProperty('disabled')).toBe(false);
    expect(await page.view.submit()).toBeNull();
    expect(page.session.reload).not.toHaveBeenCalled();
    expect(page.mail[c.send]).not.toHaveBeenCalled();
  });

  it('blocks both buttons and the language switch while signing out', async () => {
    const page = await open('authenticated');
    page.mail.endServerSession.mockReturnValue(new Promise(() => undefined));
    await (await page.view.signOut())?.click();
    expect(await (await page.view.signOut())?.getProperty('disabled')).toBe(true);
    expect(await (await page.view.continueButton())?.getProperty('disabled')).toBe(true);
    expect(await (await page.view.locale())?.getProperty('disabled')).toBe(true);
  });

  it('carries the unused token into the other language by replacing the address', async () => {
    const storage = vi.spyOn(Storage.prototype, 'setItem');
    const page = await open();
    await (await page.view.locale())?.click();
    expect(page.replace.mock.calls).toEqual([[`/vi${c.path}#${c.fragment}=${token}`]]);
    expect(page.navigate).not.toHaveBeenCalled();
    expect(page.navigateByUrl).not.toHaveBeenCalled();
    expect(storage).not.toHaveBeenCalled();
  });

  it('switches language without a token once there is none to use', async () => {
    const page = await open('anonymous', `/en${c.path}`);
    await (await page.view.locale())?.click();
    expect(page.replace.mock.calls).toEqual([[`/vi${c.path}`]]);
  });

  it('offers no language switch outside a localized deployment', async () => {
    const page = await openLinkPage(c.page, {
      url: address(token),
      base: 'https://evidgate.test/',
    });
    expect(await page.view.locale()).toBeNull();
  });

  it('starts again for a second link pasted into the same tab', async () => {
    const page = await open('anonymous', `/en${c.path}`);
    page.arrive(address(linkToken('second')));
    await page.fixture.whenStable();
    expect(await page.view.heading()).toBe(c.heading);
    await page.view.press();
    expect(page.mail[c.send].mock.calls).toEqual([[linkToken('second')]]);
  });

  it('drops the answer for a link that a second one replaced', async () => {
    const page = await open();
    let refuse!: (reason: unknown) => void;
    page.mail[c.send].mockReturnValue(new Promise((_, reject) => (refuse = reject)));
    await page.view.press();
    page.arrive(address(linkToken('second')));
    refuse(apiFailure('unexpected', { status: 500 }));
    await page.fixture.whenStable();
    expect(await page.view.heading()).toBe(c.heading);
    expect(await page.view.announced()).not.toContain('Try again');
    expect(await (await page.view.submit())?.getProperty('disabled')).toBe(false);
  });

  it('leaves an arrival of the other kind alone', async () => {
    const page = await open('anonymous', `/en${c.path}`);
    page.arrive(c.path === '/invite' ? '/en/sign-in/magic#t=other' : '/en/invite#invite_token=x');
    await page.fixture.whenStable();
    expect(await page.view.heading()).toBe(c.noneHeading);
  });
});
