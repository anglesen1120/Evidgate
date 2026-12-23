// Every flow of the three screens is walkable with the keyboard alone, in the
// design note's Tab order (language, theme, then content top to bottom, primary before secondary),
// every focused control shows a visible ring, Enter and Space activate, and every state change is
// announced through the live region.
//
// Runs against the PRODUCTION bundle with `page.route` answering `/v1/**`. Every interaction is
// `page.keyboard`; no `click()`.
import { expect, test, type Locator, type Page } from '@playwright/test';

import {
  ApiDouble,
  errorReply,
  gate,
  HEADING,
  INVITE,
  localePath,
  MAGIC,
  MEMBER_ADDRESS,
  NO_CONTENT,
  retryableError,
  spoken,
  syntheticToken,
} from './support';

const TOKEN = syntheticToken('keyboard');

async function input(page: Page): Promise<void> {
  await expect(page.locator('#mail-link-email')).toBeVisible();
}

/** A focus ring is either an outline or a box shadow the unhovered control does not have. */
async function hasRing(target: Locator): Promise<boolean> {
  return target.evaluate((element) => {
    const style = getComputedStyle(element);
    const outline = style.outlineStyle !== 'none' && Number.parseFloat(style.outlineWidth) > 0;
    return outline || style.boxShadow !== 'none';
  });
}

/** Presses Tab once and asserts the named control holds focus with a visible ring. */
async function tabTo(page: Page, selector: string): Promise<Locator> {
  await page.keyboard.press('Tab');
  const target = page.locator(selector).first();
  await expect(target, `Tab lands on ${selector}`).toBeFocused();
  expect(await hasRing(target), `${selector} shows a visible focus ring`).toBe(true);
  return target;
}

/** A heading focused only so the change is announced: a title is not a control and draws no ring. */
async function reachedHeading(page: Page, text: string): Promise<void> {
  const heading = page.locator(HEADING);
  await expect(heading).toHaveText(text);
  await expect(heading, 'focus stays on the page heading').toBeFocused();
  await expect(heading, 'a tabindex=-1 heading draws no ring').toHaveCSS('outline-style', 'none');
}

test('login mail form: Tab order, Enter submits, live announcements, Back by keyboard', async ({
  page,
}) => {
  const api = new ApiDouble();
  await api.install(page);
  await page.goto(localePath('en', '/login'));
  await input(page);
  expect(
    (await page.evaluate(() => document.activeElement?.tagName)) ?? '',
    'no focus on load',
  ).toBe('BODY');

  await tabTo(page, '.locale-toggle');
  await tabTo(page, '.theme-toggle');
  await tabTo(page, '.primary-provider');
  await tabTo(page, '#mail-link-email');
  await tabTo(page, '.mail-submit');

  // Enter on an empty form: the field error is announced and focus returns to the input.
  await page.keyboard.press('Enter');
  await expect(page.locator('app-field-feedback')).toContainText('Enter a valid email address.');
  await expect(page.locator('#mail-link-email')).toBeFocused();
  await expect(page.locator('#mail-link-email')).toHaveAttribute('aria-invalid', 'true');
  await expect.poll(async () => spoken(page)).toContain('Enter a valid email address.');

  await page.keyboard.type('not-an-email');
  await page.keyboard.press('Enter');
  await expect(page.locator('#mail-link-email')).toBeFocused();
  await expect(page.locator('app-field-feedback')).toContainText('Enter a valid email address.');

  // Correct it and submit with Enter: the sending state is announced, the input keeps focus.
  await page.keyboard.press('ControlOrMeta+A');
  await page.keyboard.type(MEMBER_ADDRESS);
  await expect(page.locator('#mail-link-email')).toHaveValue(MEMBER_ADDRESS);
  const held = gate();
  api.holdRequest = held.promise;
  await page.keyboard.press('Enter');
  await expect(page.locator('.mail-submit')).toBeDisabled();
  await expect(page.locator('.mail-submit')).toHaveAttribute('aria-busy', 'true');
  await expect(page.locator('#mail-link-email')).toBeFocused();
  await expect.poll(async () => spoken(page)).toContain('Sending…');

  held.release();
  const heading = page.locator('.mail-sent h2');
  await expect(heading).toHaveText('Check your inbox');
  await expect(heading).toBeFocused();
  await expect.poll(async () => spoken(page)).toContain('Check your inbox');

  // Main content top to bottom: the only stop after the heading is Back.
  await tabTo(page, '.mail-back');
  await page.keyboard.press('Space');
  await expect(page.locator('#mail-link-email')).toBeFocused();
  await expect(page.locator('#mail-link-email')).toHaveValue('');
  await expect(page.locator('.mail-sent')).toHaveCount(0);
  await expect(page.locator('#mail-link-email')).not.toHaveAttribute('aria-invalid', 'true');
  await expect(page.locator('app-field-feedback')).not.toContainText(
    'Enter a valid email address.',
  );
});

test('login mail form: a retryable 429 is announced and Retry works by keyboard', async ({
  page,
}) => {
  const api = new ApiDouble();
  api.requestLink = retryableError(429, 'rate_limited', '0');
  await api.install(page);
  await page.goto(localePath('en', '/login'));
  await input(page);
  await page.locator('#mail-link-email').focus();
  await page.keyboard.type(MEMBER_ADDRESS);
  await page.keyboard.press('Enter');

  await expect(page.locator('app-retry-after')).toBeVisible();
  await expect.poll(async () => spoken(page)).toContain('Too many requests. Wait, then try again.');
  const panel = page.locator('.mail-refusal');
  await expect(panel).toBeFocused();
  await expect(panel).toHaveCSS('outline-style', 'solid');
  await expect(panel).toHaveCSS('outline-width', '2px');
  const retry = page.locator('app-retry-after button');
  await expect(retry).toBeEnabled();
  api.requestLink = { status: 202, body: {} };
  await tabTo(page, 'app-retry-after button');
  await page.keyboard.press('Enter');
  await expect(page.locator('.mail-sent h2')).toHaveText('Check your inbox');
  await expect.poll(async () => spoken(page)).toContain('Check your inbox');
});

test('magic link: Tab order, Enter sends, 401 announces and the heading holds focus', async ({
  page,
}) => {
  const api = new ApiDouble();
  api.verify = errorReply(401, 'token_invalid');
  await api.install(page);
  await page.goto(localePath('en', MAGIC, `#t=${TOKEN}`));
  await expect(page.locator('.submit')).toBeVisible();
  expect((await page.evaluate(() => document.activeElement?.tagName)) ?? '').toBe('BODY');

  await tabTo(page, '.locale-toggle');
  await tabTo(page, '.theme-toggle');
  await tabTo(page, '.submit');

  const held = gate();
  api.hold = held.promise;
  await page.keyboard.press('Enter');
  await expect(page.locator('.submit')).toBeDisabled();
  await expect(page.locator('.submit')).toHaveAttribute('aria-busy', 'true');
  await reachedHeading(page, 'Confirm sign-in');
  await expect.poll(async () => spoken(page)).toContain('Signing in…');

  held.release();
  await reachedHeading(page, 'This link cannot be used');
  await expect
    .poll(async () => spoken(page))
    .toContain('This link cannot be used. It may have been opened in a different browser');
  await expect(page.locator('.submit')).toHaveCount(0);

  await tabTo(page, '.new-link');
  await page.keyboard.press('Enter');
  await expect.poll(() => new URL(page.url()).pathname).toBe(localePath('en', '/login'));
  await expect(page.locator('#login-heading')).toBeFocused();
});

test('invite: Continue by keyboard lands on the invite notice, which announces itself', async ({
  page,
}) => {
  const api = new ApiDouble();
  api.invite = NO_CONTENT;
  await api.install(page);
  await page.goto(localePath('en', INVITE, `#invite_token=${TOKEN}`));
  await expect(page.locator('.submit')).toBeVisible();

  await tabTo(page, '.locale-toggle');
  await tabTo(page, '.theme-toggle');
  await tabTo(page, '.submit');

  const held = gate();
  api.hold = held.promise;
  await page.keyboard.press('Enter');
  await expect(page.locator('.submit')).toBeDisabled();
  await expect(page.locator('.submit')).toHaveAttribute('aria-busy', 'true');
  await reachedHeading(page, 'Your invitation');
  await expect.poll(async () => spoken(page)).toContain('Preparing sign-in…');

  held.release();
  await expect.poll(() => new URL(page.url()).pathname).toBe(localePath('en', '/login'));
  await expect.poll(() => new URL(page.url()).search).toBe('?reason=invite');
  await expect(page.locator('#login-heading')).toBeFocused();
  await expect(page.locator('.login-notice')).toContainText('Sign in with the invited address');
  await expect(page.locator('app-mail-link-form')).toHaveCount(0);
  // The notice is a live region, so a screen reader hears it without moving focus.
  const notice = page.locator('.login-notice');
  await expect(notice).toHaveAttribute('role', 'status');
  await expect
    .poll(async () => spoken(page))
    .toContain('Sign in with the invited address to accept');
  await tabTo(page, '.primary-provider');
});

test('signed-in invite: keyboard sign-out failure is announced and a retry that succeeds returns focus', async ({
  page,
}) => {
  const api = new ApiDouble();
  api.session = 'signed-in';
  api.logout = errorReply(500, 'internal');
  await api.install(page);
  await page.goto(localePath('en', INVITE, `#invite_token=${TOKEN}`));
  await expect(page.locator('.signed-in')).toContainText(MEMBER_ADDRESS);

  await tabTo(page, '.locale-toggle');
  await tabTo(page, '.theme-toggle');
  await tabTo(page, '.continue');
  await tabTo(page, '.sign-out');
  await page.keyboard.press('Enter');

  await reachedHeading(page, 'Your invitation');
  await expect(page.locator('app-inline-feedback')).toContainText(
    'Sign-out did not work. You are still signed in. Try again.',
  );
  await expect
    .poll(async () => spoken(page))
    .toContain('Sign-out did not work. You are still signed in. Try again.');
  await expect(page.locator('.signed-in')).toBeVisible();

  api.logout = NO_CONTENT;
  api.session = 'anonymous';
  await tabTo(page, '.continue');
  await tabTo(page, '.sign-out');
  await page.keyboard.press('Space');
  await expect(page.locator('.submit')).toHaveText('Continue');
  await reachedHeading(page, 'Your invitation');
  await expect
    .poll(async () => spoken(page))
    .toContain('You accept by signing in with the email address that was invited.');
});
