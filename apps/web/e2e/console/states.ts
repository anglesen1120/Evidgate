// Every state of the sign-in and token screens (`data-states` of 01-sign-in and 02-settings), plus the
// server answers only the built application can meet, and how to bring the app into each one.
import { expect, type Page } from '@playwright/test';

import { FIRST, OperatorMock, refuse, type Answer } from './operator-mock';

export type Locale = 'en' | 'vi';

export interface State {
  readonly id: string;
  /** The prototype page and `state` value this one is compared with; absent for app-only states. */
  readonly prototype?: {
    readonly page: '01-sign-in' | '02-settings' | '03-ai-settings' | '04-customer-sign-in';
    readonly state: string;
  };
  drive(page: Page, mock: OperatorMock, locale: Locale): Promise<void>;
}

export const consolePath = (locale: Locale, route: string): string =>
  `/internal/operator/console/${locale}/${route}`;

export const FIELD = '#settings-field-api-token-max_lifetime_days';
export const SIGN_OUT = 'header button[aria-busy]';
export const OLDER = 'ops-revision-history button[aria-busy]';
export const DIALOG = '[role="dialog"]';
export const CONSENT = '[role="alertdialog"]';

const banner = (page: Page, tone: string) => page.locator(`ops-banner [data-tone="${tone}"]`);

export async function openSettings(page: Page, locale: Locale): Promise<void> {
  await page.goto(consolePath(locale, 'settings'));
  await expect(page.locator(FIELD)).toBeVisible();
}

export async function publish(page: Page, days: string): Promise<void> {
  await page.locator(FIELD).fill(days);
  await page.locator('form button[type="submit"]').click();
}

async function conflict(page: Page, mock: OperatorMock, locale: Locale): Promise<void> {
  await openSettings(page, locale);
  mock.supersede(120);
  await publish(page, '180');
  await expect(page.locator('ops-conflict-panel table')).toBeVisible();
}

async function choose(page: Page, mock: OperatorMock, locale: Locale, index: number) {
  await conflict(page, mock, locale);
  await page.locator('ops-conflict-panel button').nth(index).click();
  await expect(banner(page, 'info')).toBeVisible();
}

async function openRevision(page: Page, mock: OperatorMock, locale: Locale): Promise<void> {
  await openSettings(page, locale);
  // Newest first: the second row is revision 2, the one the prototype's dialog draws.
  await page.locator('tbody button').nth(1).click();
  await expect(page.locator(DIALOG)).toBeVisible();
}

function refusedSignIn(reason: string, query = ''): State {
  return {
    id: `sign-in-${reason}`,
    prototype: { page: '01-sign-in', state: reason },
    async drive(page, _mock, locale) {
      await page.goto(consolePath(locale, `sign-in?reason=${reason}${query}`));
      await expect(page.locator('ops-banner h2')).toBeFocused();
    },
  };
}

function failedRead(id: string, state: string, answer: Answer): State {
  return {
    id,
    prototype: { page: '02-settings', state },
    async drive(page, mock, locale) {
      mock.script('settings', answer);
      await page.goto(consolePath(locale, 'settings'));
      await expect(banner(page, 'destructive').locator('h2')).toBeFocused();
    },
  };
}

function refusedPublish(id: string, answer: Answer): State {
  return {
    id,
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      mock.script('publish', answer);
      await publish(page, '180');
      await expect(page.locator('ops-banner, [aria-invalid="true"]').first()).toBeVisible();
    },
  };
}

export const STATES: readonly State[] = [
  {
    id: 'sign-in-default',
    prototype: { page: '01-sign-in', state: 'default' },
    async drive(page, _mock, locale) {
      await page.goto(consolePath(locale, 'sign-in'));
      await expect(page.locator('main a')).toBeVisible();
    },
  },
  {
    id: 'sign-in-loading',
    prototype: { page: '01-sign-in', state: 'loading' },
    async drive(page, _mock, locale) {
      await page.goto(consolePath(locale, 'sign-in'));
      // Not `click()`, which waits for the navigation the mock answers without ever leaving.
      await page.locator('main a').dispatchEvent('click');
      await expect(page.locator('main [role="status"]')).toBeVisible();
    },
  },
  refusedSignIn('refused'),
  refusedSignIn('attempt'),
  refusedSignIn('unavailable'),
  refusedSignIn('throttled', '&wait=60'),
  refusedSignIn('closed'),
  {
    id: 'sign-in-signed-out',
    prototype: { page: '01-sign-in', state: 'signed-out' },
    async drive(page, _mock, locale) {
      await openSettings(page, locale);
      await page.locator(SIGN_OUT).click();
      await expect(banner(page, 'info').locator('h2')).toBeFocused();
    },
  },
  {
    id: 'sign-in-expired',
    prototype: { page: '01-sign-in', state: 'expired' },
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      await mock.elapse(31 * 60_000);
      await expect(banner(page, 'warning').locator('h2')).toBeFocused();
    },
  },
  {
    id: 'default',
    prototype: { page: '02-settings', state: 'default' },
    async drive(page, _mock, locale) {
      await openSettings(page, locale);
      await expect(page.locator('tbody tr')).toHaveCount(3);
    },
  },
  {
    id: 'loading',
    prototype: { page: '02-settings', state: 'loading' },
    async drive(page, mock, locale) {
      mock.script('settings', { kind: 'hold' });
      await page.goto(consolePath(locale, 'settings'));
      await expect(page.locator('app-loading-pattern')).toBeVisible();
    },
  },
  {
    id: 'empty',
    prototype: { page: '02-settings', state: 'empty' },
    async drive(page, mock, locale) {
      mock.revisions = [FIRST];
      await openSettings(page, locale);
      await expect(page.locator('tbody tr')).toHaveCount(1);
    },
  },
  failedRead('error', 'error', refuse(503, 'unavailable')),
  failedRead('refused', 'refused', refuse(403, 'forbidden')),
  {
    id: 'success',
    prototype: { page: '02-settings', state: 'success' },
    async drive(page, _mock, locale) {
      await openSettings(page, locale);
      await publish(page, '180');
      await expect(banner(page, 'success').locator('h2')).toBeFocused();
      await expect(page.locator('tbody tr')).toHaveCount(4);
    },
  },
  {
    id: 'invalid',
    prototype: { page: '02-settings', state: 'invalid' },
    async drive(page, _mock, locale) {
      await openSettings(page, locale);
      await publish(page, '5000');
      await expect(page.locator(FIELD)).toHaveAttribute('aria-invalid', 'true');
    },
  },
  {
    id: 'stale',
    prototype: { page: '02-settings', state: 'stale' },
    drive: conflict,
  },
  {
    id: 'stale-current',
    prototype: { page: '02-settings', state: 'stale-current' },
    drive: (page, mock, locale) => choose(page, mock, locale, 0),
  },
  {
    id: 'stale-kept',
    prototype: { page: '02-settings', state: 'stale-kept' },
    drive: (page, mock, locale) => choose(page, mock, locale, 1),
  },
  {
    id: 'stale-published',
    prototype: { page: '02-settings', state: 'stale-published' },
    async drive(page, mock, locale) {
      await choose(page, mock, locale, 1);
      await page.locator('form button[type="submit"]').click();
      await expect(banner(page, 'success')).toBeVisible();
      await expect(page.locator('tbody tr')).toHaveCount(5);
    },
  },
  {
    id: 'revision',
    prototype: { page: '02-settings', state: 'revision' },
    drive: openRevision,
  },
  {
    id: 'copied',
    prototype: { page: '02-settings', state: 'copied' },
    async drive(page, mock, locale) {
      await openRevision(page, mock, locale);
      await page.locator(`${DIALOG} button`).last().click();
      await expect(page.locator(DIALOG)).toHaveCount(0);
      await expect(page.locator(FIELD)).toBeFocused();
      await expect(page.locator(FIELD)).toHaveValue('365');
    },
  },
  {
    id: 'expired',
    prototype: { page: '02-settings', state: 'expired' },
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      mock.endSession();
      await publish(page, '180');
      await expect(banner(page, 'warning').locator('h2')).toBeFocused();
    },
  },
  {
    id: 'expiring',
    prototype: { page: '02-settings', state: 'expiring' },
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      await mock.elapse(28 * 60_000 + 30_000);
      await expect(page.locator(DIALOG)).toBeVisible();
    },
  },
  {
    id: 'expiring-failed',
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      await mock.elapse(28 * 60_000 + 30_000);
      mock.script('session', refuse(503, 'unavailable'));
      await page.locator(`${DIALOG} [data-stay]`).click();
      await expect(page.locator(`${DIALOG} [role="alert"]`)).toBeVisible();
    },
  },
  {
    id: 'sign-out-failed',
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      mock.script('signOut', refuse(503, 'unavailable'));
      await page.locator(SIGN_OUT).click();
      await expect(page.locator('header [role="alert"]')).toBeVisible();
    },
  },
  {
    id: 'publishing',
    async drive(page, mock, locale) {
      await openSettings(page, locale);
      mock.script('publish', { kind: 'hold' });
      await publish(page, '180');
      await expect(page.locator('form button[type="submit"]')).toHaveAttribute('aria-busy', 'true');
    },
  },
  refusedPublish(
    'publish-invalid',
    refuse(422, 'validation_failed', { path: '/fields/max_lifetime_days' }),
  ),
  refusedPublish('publish-refused-values', refuse(422, 'settings_check_failed')),
  refusedPublish('publish-precondition-required', refuse(428, 'precondition_required')),
  refusedPublish('publish-throttled', refuse(429, 'rate_limited', { retryAfter: 30 })),
  refusedPublish('publish-unavailable', refuse(503, 'unavailable')),
  refusedPublish('publish-csrf', refuse(403, 'csrf_failed')),
  refusedPublish('publish-unconfirmed', { kind: 'lost' }),
  refusedPublish('publish-refused', refuse(403, 'forbidden')),
  {
    id: 'history-older',
    async drive(page, mock, locale) {
      mock.pageSize = 2;
      await openSettings(page, locale);
      await expect(page.locator('tbody tr')).toHaveCount(2);
    },
  },
  {
    id: 'history-failed',
    async drive(page, mock, locale) {
      mock.pageSize = 2;
      await openSettings(page, locale);
      mock.script('history', refuse(503, 'unavailable'));
      await page.locator(OLDER).click();
      await expect(page.locator('ops-revision-history [role="alert"]')).toBeVisible();
    },
  },
];
