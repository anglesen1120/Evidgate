// Every state of the customer sign-in and mail screen (04-customer-sign-in), plus the server answers
// only the built application can meet.
import { expect, type Page } from '@playwright/test';

import type { TestResult } from './mail-mock';
import { OperatorMock, refuse, type Answer } from './operator-mock';
import { ENTRA_CLIENT_ID, type Provider } from './sign-in-mock';
import { CONSENT, consolePath, DIALOG, type Locale, type State } from './states';

/** A value that must never show up anywhere but the input it is typed into. */
export const TYPED_SECRET = 'e2e-typed-secret-value';

export const clientField = (provider: Provider) => `#settings-field-${provider}-client_id`;
export const secretField = (provider: Provider) => `#settings-field-${provider}-client_secret`;
export const publishButton = (provider: Provider) =>
  `form:has(${secretField(provider)}) button[type="submit"]`;
export const MAIL_KEY = '#settings-field-mail-api_key';
export const SENDER_FIELD = '#settings-field-mail-sender';
export const MAGIC_SWITCH = '#settings-field-magic-link-default_enabled';
export const MAIL_PUBLISH = `form:has(${MAIL_KEY}) button[type="submit"]`;
export const MAGIC_PUBLISH = `form:has(${MAGIC_SWITCH}) button[type="submit"]`;
export const SEND_TEST = 'ops-mail-test [hlmCardContent] > button';

const SETTINGS_READS = [
  'google-settings',
  'entra-settings',
  'magicSettings',
  'mailSettings',
] as const;

const banner = (page: Page, tone: string) => page.locator(`ops-banner [data-tone="${tone}"]`);
/** The consent dialog hands focus back to Publish, far below the answer: the banner has to take it. */
const REFUSAL_FOCUSED = 'ops-banner [data-tone="destructive"] h2:focus';

export async function openSignIn(page: Page, locale: Locale): Promise<void> {
  await page.goto(consolePath(locale, 'customer-sign-in'));
  await expect(page.locator(secretField('google'))).toBeVisible();
  await expect(page.locator(secretField('entra'))).toBeVisible();
  await expect(page.locator(MAGIC_SWITCH)).toBeVisible();
  await expect(page.locator(MAIL_KEY)).toBeVisible();
}

export async function publishMail(page: Page, key = TYPED_SECRET): Promise<void> {
  await page.locator(MAIL_KEY).fill(key);
  await page.locator(MAIL_PUBLISH).click();
}

export async function publishSignIn(
  page: Page,
  provider: Provider,
  secret = TYPED_SECRET,
): Promise<void> {
  await page.locator(secretField(provider)).fill(secret);
  await page.locator(publishButton(provider)).click();
}

/** Answers the consent dialog a secret publish waits behind; Cancel comes first in it. */
export async function consent(page: Page): Promise<void> {
  await page.locator(`${CONSENT} button`).last().click();
  await expect(page.locator(CONSENT)).toHaveCount(0);
}

async function conflict(page: Page, mock: OperatorMock, locale: Locale): Promise<void> {
  await openSignIn(page, locale);
  mock.signIn.supersede('google', 'their-client.apps.googleusercontent.com');
  await page.locator(clientField('google')).fill('my-client.apps.googleusercontent.com');
  await publishSignIn(page, 'google');
  await consent(page);
  await expect(page.locator('ops-conflict-panel table')).toBeVisible();
}

async function choose(page: Page, mock: OperatorMock, locale: Locale, index: number) {
  await conflict(page, mock, locale);
  await page.locator('ops-conflict-panel button').nth(index).click();
  await expect(banner(page, 'info')).toBeVisible();
}

function state(id: string, prototype: string | null, drive: State['drive']): State {
  return {
    id: `signin-${id}`,
    ...(prototype === null ? {} : { prototype: { page: '04-customer-sign-in', state: prototype } }),
    drive,
  };
}

/** Publishes Google with a typed secret against a scripted answer. */
function refused(id: string, prototype: string | null, answer: Answer, settled: string): State {
  return state(id, prototype, async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.script('google-publish', answer);
    await publishSignIn(page, 'google');
    await consent(page);
    await expect(page.locator(settled).first()).toBeVisible();
    await expect(page.locator(secretField('google'))).toHaveCount(
      answer.kind === 'refuse' && answer.code === 'forbidden' ? 0 : 1,
    );
  });
}

function failedRead(id: string, prototype: string, answer: Answer): State {
  return state(id, prototype, async (page, mock, locale) => {
    for (const endpoint of SETTINGS_READS) mock.script(endpoint, answer);
    await page.goto(consolePath(locale, 'customer-sign-in'));
    await expect(banner(page, 'destructive').locator('h2')).toBeFocused();
  });
}

function published(provider: Provider): State {
  return state(`success-${provider}`, 'success', async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await publishSignIn(page, provider);
    await consent(page);
    await expect(banner(page, 'success').locator('h2')).toBeFocused();
    await expect(page.locator(secretField(provider))).toHaveValue('');
  });
}

const rejected = (reason: string): Answer =>
  refuse(422, 'settings_check_failed', { path: '/secrets/client_secret', reason });

/** Publishes the mail settings with a typed key against a scripted answer. */
function mailRefused(id: string, path: string, reason: string): State {
  return state(`mail-${id}`, 'invalid', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.script('mailPublish', refuse(422, 'settings_check_failed', { path, reason }));
    await publishMail(page);
    await consent(page);
    const name = path.slice(path.lastIndexOf('/') + 1);
    await expect(page.locator(`[id="settings-field-mail-${name}-error"]`)).toBeVisible();
    await expect(page.locator(MAIL_KEY)).toHaveValue('');
  });
}

/** Sends one test and lets the first read of its result answer `result`. */
function tested(id: string, prototype: string | null, result: TestResult): State {
  return state(`test-${id}`, prototype, async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.mail.result = result;
    await page.locator(SEND_TEST).click();
    await expect(page.locator('ops-mail-test ops-banner h2')).toBeFocused();
    if (result.state === 'queued') return;
    await mock.elapse(3000);
    await expect(page.locator('ops-mail-test ops-banner [data-tone="info"]')).toHaveCount(0);
  });
}

function notSent(id: string, answer: Answer): State {
  return state(`test-${id}`, null, async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.script('mailTest', answer);
    await page.locator(SEND_TEST).click();
    await expect(page.locator('ops-mail-test ops-banner h2')).toBeFocused();
  });
}

export const SIGN_IN_STATES: readonly State[] = [
  state('default', 'default', async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await expect(page.locator('tbody tr')).toHaveCount(6);
  }),
  state('loading', 'loading', async (page, mock, locale) => {
    for (const endpoint of SETTINGS_READS) mock.script(endpoint, { kind: 'hold' });
    await page.goto(consolePath(locale, 'customer-sign-in'));
    await expect(page.locator('app-loading-pattern')).toBeVisible();
  }),
  state('empty', 'empty', async (page, mock, locale) => {
    mock.signIn.clear('google');
    mock.signIn.clear('entra');
    mock.mail.clear();
    await openSignIn(page, locale);
  }),
  state('magic-published', 'success', async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await page.locator(MAGIC_SWITCH).click();
    await page.locator(MAGIC_PUBLISH).click();
    await expect(banner(page, 'success').locator('h2')).toBeFocused();
  }),
  state('magic-stale', 'stale', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.mail.supersede('magic', { default_enabled: true });
    await page.locator(MAGIC_SWITCH).click();
    await page.locator(MAGIC_PUBLISH).click();
    await expect(page.locator('ops-conflict-panel table')).toBeVisible();
  }),
  state('magic-refused', 'invalid', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.script(
      'magicPublish',
      refuse(422, 'settings_check_failed', {
        path: '/fields/default_enabled',
        reason: 'invalid_type',
      }),
    );
    await page.locator(MAGIC_PUBLISH).click();
    await expect(page.locator(`${MAGIC_SWITCH}[aria-invalid="true"]`)).toBeVisible();
  }),
  state('mail-published', 'success-other', async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await publishMail(page);
    await consent(page);
    await expect(banner(page, 'success').locator('h2')).toBeFocused();
    await expect(page.locator(MAIL_KEY)).toHaveValue('');
  }),
  state('mail-first-save-missing', null, async (page, mock, locale) => {
    mock.mail.clear();
    await openSignIn(page, locale);
    await page.locator(SENDER_FIELD).fill('no-reply@example.test');
    await page.locator(MAIL_PUBLISH).click();
    await expect(page.locator(MAIL_KEY)).toHaveAttribute('aria-invalid', 'true');
  }),
  mailRefused('provider', '/fields/provider', 'invalid'),
  mailRefused('sender', '/fields/sender', 'unverified_sender'),
  mailRefused('key', '/secrets/api_key', 'send_only_key'),
  state('mail-stale', 'stale', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.mail.supersede('mail', { provider: 'resend', sender: 'alerts@example.test' });
    await page.locator(SENDER_FIELD).fill('team@example.test');
    await publishMail(page);
    await consent(page);
    await expect(page.locator('ops-conflict-panel table')).toBeVisible();
    await expect(page.locator(MAIL_KEY)).toHaveValue('');
  }),
  tested('queued', 'test-queued', { state: 'queued' }),
  tested('accepted', 'test-accepted', { state: 'provider_accepted' }),
  tested('failed', 'test-failed', { state: 'failed', failure_code: 'provider_refused' }),
  tested('suppressed', 'test-failed', { state: 'suppressed', failure_code: 'address_suppressed' }),
  state('test-stopped', null, async (page, mock, locale) => {
    await openSignIn(page, locale);
    await page.locator(SEND_TEST).click();
    const result = page.locator('ops-mail-test ops-banner');
    await expect(result.locator('h2')).toBeFocused();
    const reads = () =>
      mock.calls.filter((call) => /GET .*\/mail\/diagnostics\//.test(call)).length;
    for (let read = 1; read <= 10; read += 1) {
      await mock.elapse(3000);
      await expect.poll(reads).toBe(read);
    }
    await mock.elapse(30_000);
    expect(reads()).toBe(10);
  }),
  notSent('rate-limited', refuse(429, 'rate_limited', { retryAfter: 1200 })),
  notSent('no-recipient', refuse(409, 'diagnostic_recipient_missing')),
  notSent('mail-disabled', refuse(409, 'mail_disabled')),
  notSent('stale', refuse(412, 'precondition_failed')),
  state('test-reauth', 'reauth', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.script('mailTest', refuse(403, 'sign_in_required'));
    await page.locator(SEND_TEST).click();
    await expect(page.locator(DIALOG)).toBeVisible();
  }),
  state('empty-secret-missing', null, async (page, mock, locale) => {
    mock.signIn.clear('google');
    await openSignIn(page, locale);
    await page.locator(clientField('google')).fill(ENTRA_CLIENT_ID);
    await page.locator(publishButton('google')).click();
    await expect(page.locator(secretField('google'))).toHaveAttribute('aria-invalid', 'true');
  }),
  failedRead('error', 'error', refuse(503, 'unavailable')),
  failedRead('refused', 'refused', refuse(403, 'forbidden')),
  state('one-card-failed', null, async (page, mock, locale) => {
    mock.script('entra-settings', refuse(503, 'unavailable'));
    await page.goto(consolePath(locale, 'customer-sign-in'));
    await expect(page.locator(secretField('google'))).toBeVisible();
    await expect(banner(page, 'destructive')).toBeVisible();
  }),
  published('google'),
  published('entra'),
  refused('invalid', 'invalid', rejected('client_rejected'), '[aria-invalid="true"]'),
  refused('not-verified', null, rejected('not_verified'), '[aria-invalid="true"]'),
  refused('timeout', null, rejected('validation_timeout'), '[aria-invalid="true"]'),
  refused('secret-unavailable', null, refuse(409, 'secret_unavailable'), REFUSAL_FOCUSED),
  refused('publish-unconfirmed', null, { kind: 'lost' }, REFUSAL_FOCUSED),
  refused('publish-refused', null, refuse(403, 'forbidden'), 'ops-load-failure'),
  state('consent', null, async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await publishSignIn(page, 'google');
    await expect(page.locator(CONSENT)).toBeVisible();
  }),
  state('reauth', 'reauth', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.recentSignIn = false;
    await publishSignIn(page, 'google');
    await expect(page.locator(DIALOG)).toBeVisible();
    await expect(page.locator(CONSENT)).toHaveCount(0);
  }),
  // The sign-in aged between the check and the publish: the server's refusal says so instead.
  refused('reauth-server', null, refuse(403, 'sign_in_required'), DIALOG),
  refused('publishing', null, { kind: 'hold' }, 'button[aria-busy="true"]'),
  state('client-id-invalid', null, async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await page.locator(clientField('google')).fill('');
    await page.locator(publishButton('google')).click();
    await expect(page.locator(clientField('google'))).toHaveAttribute('aria-invalid', 'true');
  }),
  state('stale', 'stale', conflict),
  state('stale-current', 'stale-current', (page, mock, locale) => choose(page, mock, locale, 0)),
  state('stale-kept', 'stale-kept', (page, mock, locale) => choose(page, mock, locale, 1)),
  state('stale-published', 'stale-published', async (page, mock, locale) => {
    await choose(page, mock, locale, 1);
    await page.locator(publishButton('google')).click();
    await expect(banner(page, 'success')).toBeVisible();
  }),
  state('revision', null, async (page, _mock, locale) => {
    await openSignIn(page, locale);
    await page.locator('ops-revision-history tbody button').first().click();
    await expect(page.locator(DIALOG)).toBeVisible();
  }),
  state('expired', 'expired', async (page, mock, locale) => {
    await openSignIn(page, locale);
    mock.endSession();
    await publishSignIn(page, 'google');
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
];
