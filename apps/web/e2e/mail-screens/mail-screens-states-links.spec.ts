// Every state of /sign-in/magic and /invite once, at desktop/light/en with a screenshot.
//
// Runs against the PRODUCTION bundle (`playwright.config.ts`): the page makes real HTTP calls that
// `page.route` answers, so what renders is the shipped screen. Screenshots are returned as buffers;
// nothing is written to disk unless `EVIDGATE_SHOTS_DIR` is set.
import { expect, test } from '@playwright/test';

import {
  active,
  linkReady,
  MEMBER,
  ROUTES,
  snap,
  tokenTail,
  type LinkKind,
} from './mail-screens-states-support';
import {
  ApiDouble,
  errorReply,
  gate,
  HEADING,
  holdAnswers,
  INVITE,
  localePath,
  NO_CONTENT,
  spoken,
  TOKEN_INVALID,
  TOO_MANY,
  UNAVAILABLE,
  VIEWPORTS,
  type Reply,
} from './support';

test.use({ bypassCSP: true, viewport: VIEWPORTS.desktop });

interface RefusalCase {
  readonly name: string;
  readonly kind: LinkKind;
  readonly reply: Reply;
  readonly heading: string;
  readonly spoken: string;
  readonly focusHeading: boolean;
  readonly control: string;
  readonly controlText?: string;
}

const REFUSALS: readonly RefusalCase[] = [
  {
    name: 'magic-401',
    kind: 'magic',
    reply: TOKEN_INVALID,
    heading: 'This link cannot be used',
    spoken: 'This link cannot be used. It may have been opened in a different browser',
    focusHeading: true,
    control: '.new-link',
    controlText: 'Send a new link',
  },
  {
    name: 'magic-403-disabled',
    kind: 'magic',
    reply: errorReply(403, 'account_disabled'),
    heading: 'Your account is disabled',
    spoken: "Your account is disabled. Ask your organization's administrator",
    focusHeading: true,
    control: '.to-sign-in',
    controlText: 'Go to sign-in',
  },
  {
    name: 'magic-403-no-membership',
    kind: 'magic',
    reply: errorReply(403, 'no_membership'),
    heading: 'You cannot sign in this way',
    spoken: 'You cannot sign in this way. This account has no active membership',
    focusHeading: true,
    control: '.to-sign-in',
    controlText: 'Go to sign-in',
  },
  {
    name: 'magic-429',
    kind: 'magic',
    reply: TOO_MANY,
    heading: 'Confirm sign-in',
    spoken: 'Too many attempts. Wait, then try again.',
    focusHeading: true,
    control: 'app-retry-after',
  },
  {
    name: 'magic-503',
    kind: 'magic',
    reply: UNAVAILABLE,
    heading: 'Confirm sign-in',
    spoken: 'Sign-in with this link is not available right now.',
    focusHeading: true,
    control: 'app-retry-after',
  },
  {
    name: 'magic-failed',
    kind: 'magic',
    reply: errorReply(500, 'internal'),
    heading: 'Confirm sign-in',
    spoken: 'Sign-in did not finish. Try again, or ask for a new link.',
    focusHeading: true,
    control: '.submit',
    controlText: 'Sign in',
  },
  {
    name: 'invite-422',
    kind: 'invite',
    reply: errorReply(422, 'invalid_token'),
    heading: 'This link is not valid',
    spoken: 'This link is not valid. Open the invite link in your email again',
    focusHeading: true,
    control: '.to-sign-in',
    controlText: 'Go to sign-in',
  },
  {
    name: 'invite-429',
    kind: 'invite',
    reply: TOO_MANY,
    heading: 'Your invitation',
    spoken: 'Too many attempts. Wait, then try again.',
    focusHeading: true,
    control: 'app-retry-after',
  },
  {
    name: 'invite-503',
    kind: 'invite',
    reply: UNAVAILABLE,
    heading: 'Your invitation',
    spoken: 'Invitations cannot be processed right now.',
    focusHeading: true,
    control: 'app-retry-after',
  },
  {
    name: 'invite-failed',
    kind: 'invite',
    reply: errorReply(500, 'internal'),
    heading: 'Your invitation',
    spoken: 'Could not continue. Try again.',
    focusHeading: true,
    control: '.submit',
    controlText: 'Continue',
  },
];

for (const refusal of REFUSALS) {
  test(`refusal state ${refusal.name}`, async ({ page }) => {
    const { route, key } = ROUTES[refusal.kind];
    const api = new ApiDouble();
    if (refusal.kind === 'magic') api.verify = refusal.reply;
    else api.invite = refusal.reply;
    await api.install(page);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator('.submit')).toBeVisible();
    await page.locator('.submit').click();
    await expect(page.locator(HEADING)).toHaveText(refusal.heading);
    const control = page.locator(refusal.control).first();
    await expect(control).toBeVisible();
    if (refusal.controlText !== undefined) {
      await expect(control).toContainText(refusal.controlText);
    }
    if (refusal.focusHeading) {
      await expect.poll(async () => (await active(page)).id).toBe('link-page-heading');
    }
    await expect.poll(async () => spoken(page)).toContain(refusal.spoken);
    await snap(page, `state-${refusal.name}`);
  });
}

for (const kind of ['magic', 'invite'] as const) {
  const { route, key } = ROUTES[kind];
  const readyHeading = kind === 'magic' ? 'Confirm sign-in' : 'Your invitation';
  const signedInNote =
    kind === 'magic'
      ? 'This link has not been used. To use it, sign out first.'
      : 'The invitation has not been accepted. To use it, sign out, then sign in with the invited address.';

  test(`${kind}: checking session`, async ({ page }) => {
    const api = new ApiDouble();
    const held = gate();
    api.holdOrgs = held.promise;
    await api.install(page);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator(HEADING)).toHaveText(readyHeading);
    await expect(page.locator('app-loading-pattern')).toContainText('Checking your session…');
    await snap(page, `state-${kind}-checking`);
    held.release();
    await expect(page.locator('.submit')).toBeVisible();
  });

  test(`${kind}: signed in`, async ({ page }) => {
    const api = new ApiDouble();
    api.session = 'signed-in';
    await api.install(page);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator('.signed-in')).toHaveText(`You are signed in as ${MEMBER}.`);
    await expect(page.locator('app-link-page-frame')).toContainText(signedInNote);
    await expect(page.locator('.continue')).toHaveText('Continue to your workspace');
    await expect(page.locator('.sign-out')).toHaveText('Sign out');
    expect(await spoken(page)).toContain(`You are signed in as ${MEMBER}.`);
    await snap(page, `state-${kind}-signed-in`);
  });

  test(`${kind}: signing out`, async ({ page }) => {
    const api = new ApiDouble();
    api.session = 'signed-in';
    const held = gate();
    api.holdLogout = held.promise;
    await api.install(page);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator('.sign-out')).toBeVisible();
    await page.locator('.sign-out').click();
    await expect(page.locator('.sign-out')).toBeDisabled();
    await expect(page.locator('.sign-out')).toHaveAttribute('aria-busy', 'true');
    await expect(page.locator('.sign-out')).toHaveText('Signing out…');
    await expect(page.locator('.continue')).toBeDisabled();
    await expect.poll(async () => (await active(page)).id).toBe('link-page-heading');
    expect(await spoken(page)).toContain('Signing out…');
    await snap(page, `state-${kind}-signing-out`);
    api.session = 'anonymous';
    held.release();
    await expect(page.locator('.submit')).toBeVisible();
  });

  test(`${kind}: sign-out failed`, async ({ page }) => {
    const api = new ApiDouble();
    api.session = 'signed-in';
    api.logout = errorReply(500, 'internal');
    await api.install(page);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator('.sign-out')).toBeVisible();
    await page.locator('.sign-out').click();
    await expect(page.locator('app-inline-feedback')).toContainText(
      'Sign-out did not work. You are still signed in. Try again.',
    );
    await expect(page.locator('.signed-in')).toBeVisible();
    await expect(page.locator('.sign-out')).toBeEnabled();
    await expect.poll(async () => (await active(page)).id).toBe('link-page-heading');
    expect(await spoken(page)).toContain('Sign-out did not work. You are still signed in.');
    await snap(page, `state-${kind}-sign-out-failed`);
  });

  test(`${kind}: ready`, async ({ page }) => {
    const api = new ApiDouble();
    await linkReady(page, api, kind);
    if (kind === 'magic') {
      await expect(page.locator('app-link-page-frame main p.m-0').first()).toHaveText(
        'Press the button to sign in with this link. It works once, in the browser you asked from.',
      );
      await expect(page.locator('.submit')).toHaveText('Sign in');
    } else {
      await expect(page.locator('app-link-page-frame main p.m-0').nth(0)).toHaveText(
        'You accept by signing in with the email address that was invited.',
      );
      await expect(page.locator('app-link-page-frame main p.m-0').nth(1)).toHaveText(
        'After you press Continue you have 10 minutes and one sign-in attempt.',
      );
      await expect(page.locator('.submit')).toHaveText('Continue');
    }
    expect((await active(page)).tag, 'no focus move on first load').toBe('body');
    await snap(page, `state-${kind}-ready`);
  });

  test(`${kind}: sending`, async ({ page }) => {
    const api = new ApiDouble();
    if (kind === 'magic') api.verify = TOKEN_INVALID;
    else api.invite = errorReply(422, 'invalid_token');
    await api.install(page);
    const held = holdAnswers(api);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator('.submit')).toBeVisible();
    await page.locator('.submit').click();
    await expect(page.locator('.submit')).toBeDisabled();
    await expect(page.locator('.submit')).toHaveAttribute('aria-busy', 'true');
    await expect(page.locator('.submit')).toHaveText(
      kind === 'magic' ? 'Signing in…' : 'Preparing sign-in…',
    );
    await expect.poll(async () => (await active(page)).id).toBe('link-page-heading');
    expect(await spoken(page)).toContain(kind === 'magic' ? 'Signing in…' : 'Preparing sign-in…');
    await snap(page, `state-${kind}-sending`);
    held.release();
    await expect(page.locator('.submit')).toHaveCount(0);
  });

  test(`${kind}: no fragment`, async ({ page }) => {
    const api = new ApiDouble();
    await api.install(page);
    await page.goto(localePath('en', route));
    await expect(page.locator(HEADING)).toHaveText(
      kind === 'magic' ? 'No sign-in link here' : 'No invitation here',
    );
    await expect(page.locator('app-inline-feedback')).toContainText(
      'This page does not keep the link after a reload.',
    );
    await expect(page.locator('.submit')).toHaveCount(0);
    expect(await spoken(page), 'the no-link state announces nothing').toBe('');
    await snap(page, `state-${kind}-no-fragment`);
  });

  test(`${kind}: malformed fragment`, async ({ page }) => {
    const api = new ApiDouble();
    await api.install(page);
    await page.goto(localePath('en', route, `#${key}=not%20a%20token`));
    await expect(page.locator(HEADING)).toHaveText(
      kind === 'magic' ? 'This link is incomplete' : 'This invite link is incomplete',
    );
    await expect(page.locator('app-inline-feedback')).toBeVisible();
    await expect(page.locator('.submit')).toHaveCount(0);
    expect(await spoken(page)).toContain(
      kind === 'magic'
        ? 'Part of the link address is missing or was changed.'
        : 'Open the invite link in your email again',
    );
    await snap(page, `state-${kind}-malformed`);
  });

  test(`${kind}: session check unavailable`, async ({ page }) => {
    const api = new ApiDouble();
    api.session = 'unavailable';
    await api.install(page);
    await page.goto(localePath('en', route, tokenTail(key)));
    await expect(page.locator(HEADING)).toHaveText(readyHeading);
    await expect(page.locator('app-retry-after')).toBeVisible();
    await expect(page.locator('app-retry-after h2')).toContainText('503');
    await snap(page, `state-${kind}-session-unavailable`);
  });
}

test('magic: success hand-off', async ({ page }) => {
  const api = new ApiDouble();
  await linkReady(page, api, 'magic');
  api.session = 'signed-in';
  const callback = gate();
  let held = false;
  // The hand-off is visible while the callback page's lazy chunk is still loading.
  await page.route('**/en/*.js', async (route) => {
    const response = await route.fetch();
    const body = await response.text();
    if (body.includes('Finishing sign-in')) {
      held = true;
      await callback.promise;
    }
    await route.fulfill({ response, body });
  });
  await page.locator('.submit').click();
  await expect.poll(() => held).toBe(true);
  await expect(page.locator('app-loading-pattern')).toContainText(
    'Signed in. Taking you to your workspace…',
  );
  await expect.poll(async () => (await active(page)).id).toBe('link-page-heading');
  expect(await spoken(page)).toContain('Signed in. Taking you to your workspace…');
  await snap(page, 'state-magic-success-handoff');
  callback.release();
  await expect.poll(() => new URL(page.url()).pathname).toBe('/en/forbidden');
});

test('invite: success lands on login?reason=invite', async ({ page }) => {
  const api = new ApiDouble();
  api.invite = NO_CONTENT;
  await api.install(page);
  await page.goto(localePath('en', INVITE, tokenTail('invite_token')));
  await expect(page.locator('.submit')).toBeVisible();
  await page.locator('.submit').click();
  await expect.poll(() => new URL(page.url()).pathname).toBe(localePath('en', '/login'));
  await expect.poll(() => new URL(page.url()).search).toBe('?reason=invite');
  await expect(page.locator('.login-notice')).toContainText('Sign in with the invited address');
  await expect(page.locator('app-mail-link-form')).toHaveCount(0);
  await snap(page, 'state-invite-success-login');
});
