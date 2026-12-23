// The login screen's mail form states once each at desktop/light/en with a screenshot, plus the
// anonymity check: six different addresses all end on pixel-identical "check your inbox" screens.
//
// Runs against the PRODUCTION bundle (`playwright.config.ts`): the page makes real HTTP calls that
// `page.route` answers, so what renders is the shipped screen. Screenshots are returned as buffers;
// nothing is written to disk unless `EVIDGATE_SHOTS_DIR` is set.
import { expect, test } from '@playwright/test';

import { active, loginPage, MEMBER, sendAddress, snap } from './mail-screens-states-support';
import {
  ApiDouble,
  elementShot,
  errorReply,
  gate,
  Observation,
  spoken,
  TOO_MANY,
  UNAVAILABLE,
  VIEWPORTS,
  localePath,
} from './support';

test.use({ bypassCSP: true, viewport: VIEWPORTS.desktop });

// ---------------------------------------------------------------------------------------------
// The check-your-inbox screen is identical whatever the address
// ---------------------------------------------------------------------------------------------

test('six address cases end on pixel-identical check-your-inbox screens', async ({ browser }) => {
  const addresses = [
    { name: 'member', address: MEMBER },
    { name: 'unknown', address: 'nobody.here@example.test' },
    { name: 'disabled', address: 'dung.disabled@example.test' },
    { name: 'no-membership', address: 'noorg.member@example.test' },
    { name: 'shared', address: 'shared.address@example.test' },
    { name: 'throttled', address: 'throttled.member@example.test' },
  ];
  const buffers: Buffer[] = [];
  for (const item of addresses) {
    const context = await browser.newContext({ viewport: VIEWPORTS.desktop });
    const page = await context.newPage();
    const api = new ApiDouble();
    const obs = new Observation(page);
    await api.install(page);
    await page.goto(localePath('en', '/login'));
    await expect(page.locator('#mail-link-email')).toBeVisible();
    await page.locator('#mail-link-email').fill(item.address);
    await page.locator('.mail-submit').click();
    await expect(page.locator('.mail-sent h2')).toHaveText('Check your inbox');
    await expect.poll(async () => (await active(page)).text).toBe('Check your inbox');
    await obs.settle();
    const post = obs.requests.find(
      (request) =>
        request.method === 'POST' &&
        new URL(request.url).pathname === '/v1/auth/magic-link/request',
    );
    expect(post, `${item.name} posted its address`).toBeDefined();
    expect(JSON.parse(post!.postData ?? '')).toEqual({ email: item.address });
    buffers.push(await elementShot(page, '.mail-sent', `inbox-${item.name}`));
    await context.close();
  }
  for (const [index, buffer] of buffers.entries()) {
    expect(
      buffer.equals(buffers[0]!),
      `${addresses[index]!.name} is pixel-identical to ${addresses[0]!.name}`,
    ).toBe(true);
  }
});

// ---------------------------------------------------------------------------------------------
// Login page mail form
// ---------------------------------------------------------------------------------------------

test.describe('login mail form', () => {
  test('default', async ({ page }) => {
    const api = new ApiDouble();
    await loginPage(page, api);
    await expect(page.locator('#mail-link-heading')).toHaveText('Or get a sign-in link by email');
    await expect(page.locator('#mail-link-help')).toHaveText(
      'The link works once, in this browser only.',
    );
    await expect(page.locator('#mail-link-email')).toHaveAttribute('type', 'email');
    await expect(page.locator('.mail-submit')).toHaveText('Send sign-in link');
    await snap(page, 'login-default');
  });

  test('invalid address', async ({ page }) => {
    const api = new ApiDouble();
    const obs = new Observation(page);
    await loginPage(page, api);
    await sendAddress(page, 'not-an-email');
    await expect(page.locator('app-field-feedback')).toContainText('Enter a valid email address.');
    await expect(page.locator('#mail-link-email')).toHaveAttribute('aria-invalid', 'true');
    await expect.poll(async () => (await active(page)).id).toBe('mail-link-email');
    expect(
      obs.requests.filter((request) => request.method === 'POST'),
      'a client error sends nothing',
    ).toEqual([]);
    await snap(page, 'login-invalid');
  });

  test('sending', async ({ page }) => {
    const api = new ApiDouble();
    await loginPage(page, api);
    const held = gate();
    api.holdRequest = held.promise;
    await sendAddress(page, MEMBER);
    await expect(page.locator('.mail-submit')).toBeDisabled();
    await expect(page.locator('.mail-submit')).toHaveAttribute('aria-busy', 'true');
    await expect(page.locator('.mail-submit')).toHaveText('Sending…');
    expect(
      await page
        .locator('#mail-link-email')
        .evaluate((element: HTMLInputElement) => element.readOnly),
    ).toBe(true);
    await expect.poll(async () => (await active(page)).id).toBe('mail-link-email');
    expect(await spoken(page)).toContain('Sending…');
    await snap(page, 'login-sending');
    held.release();
    await expect(page.locator('.mail-sent')).toBeVisible();
  });

  test('sent', async ({ page }) => {
    const api = new ApiDouble();
    await loginPage(page, api);
    await sendAddress(page, MEMBER);
    await expect(page.locator('.mail-sent h2')).toHaveText('Check your inbox');
    await expect(page.locator('.mail-sent app-inline-feedback')).toContainText(
      'If this address can sign in by email, a link is on its way.',
    );
    await expect(page.locator('.mail-sent')).toContainText('No mail? Check spam');
    await expect(page.locator('.mail-back')).toHaveText('Back to the form');
    await expect.poll(async () => (await active(page)).text).toBe('Check your inbox');
    expect(await spoken(page)).toContain('Check your inbox');
    expect(
      await page.locator('main').innerText(),
      'the address is never echoed after sending',
    ).not.toContain(MEMBER);
    await snap(page, 'login-sent');
  });

  test('429 with wait', async ({ page }) => {
    const api = new ApiDouble();
    api.requestLink = TOO_MANY;
    await loginPage(page, api);
    await sendAddress(page, MEMBER);
    await expect(page.locator('app-retry-after')).toBeVisible();
    await expect(page.locator('app-retry-after h2')).toContainText('429');
    await expect(page.locator('.mail-submit')).toHaveCount(0);
    expect(await spoken(page)).toContain('Too many requests. Wait, then try again.');
    await expect.poll(async () => (await active(page)).text).toContain('429');
    await snap(page, 'login-429');
  });

  test('503 unavailable', async ({ page }) => {
    const api = new ApiDouble();
    api.requestLink = UNAVAILABLE;
    await loginPage(page, api);
    await sendAddress(page, MEMBER);
    await expect(page.locator('app-retry-after h2')).toContainText('503');
    await expect(page.locator('#mail-link-email')).toHaveValue(MEMBER);
    expect(await spoken(page)).toContain('Email links are not available right now.');
    await snap(page, 'login-503');
  });

  test('other failure', async ({ page }) => {
    const api = new ApiDouble();
    api.requestLink = errorReply(500, 'internal');
    await loginPage(page, api);
    await sendAddress(page, MEMBER);
    await expect(page.locator('app-inline-feedback')).toContainText(
      'The request did not go through. Try again.',
    );
    await expect(page.locator('.mail-submit')).toBeEnabled();
    await expect.poll(async () => (await active(page)).className).toContain('mail-submit');
    expect(await spoken(page)).toContain('The request did not go through. Try again.');
    await snap(page, 'login-other-failure');
  });

  test('magic_link false: nothing shown', async ({ page }) => {
    const api = new ApiDouble();
    api.providers = { status: 200, body: { providers: ['google'], magic_link: false } };
    await loginPage(page, api);
    await expect(page.locator('.primary-provider')).toBeVisible();
    await expect(page.locator('app-mail-link-form')).toHaveCount(0);
    await expect(page.locator('main [hlmseparator]')).toHaveCount(0);
    await snap(page, 'login-magic-link-off');
  });

  test('/login?reason=invite', async ({ page }) => {
    const api = new ApiDouble();
    await loginPage(page, api, '?reason=invite');
    await expect(page.locator('.primary-provider')).toBeVisible();
    await expect(page.locator('.login-notice')).toContainText(
      'Sign in with the invited address to accept',
    );
    await expect(page.locator('.login-notice')).toContainText(
      'The invitation is held for 10 minutes and one sign-in attempt.',
    );
    await expect(page.locator('app-mail-link-form')).toHaveCount(0);
    await snap(page, 'login-reason-invite');
  });
});
