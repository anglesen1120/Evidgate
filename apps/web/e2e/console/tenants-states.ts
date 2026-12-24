// Every state of the tenants screen (`data-states` of 06-tenants that the product has), plus the
// server answers only the built application can meet, and how to bring the app into each one.
import { expect, type Page } from '@playwright/test';

import { type OperatorMock, refuse } from './operator-mock';
import { consolePath, type Locale } from './states';
import { mockGrant, ORG_A, PROJECT, type TenantsMock } from './tenants-mock';

export interface TenantState {
  readonly id: string;
  /** The prototype `state` value this one is compared with; absent for app-only states. */
  readonly prototype?: string;
  drive(page: Page, mock: TenantsMock, operator: OperatorMock, locale: Locale): Promise<void>;
}

/**
 * Text no bundle translates: what the fake server and these tests put on screen, and the parts of
 * Chrome's own date field, which it names in the browser's language.
 */
export const TENANT_DATA =
  /example-project|evidence\.results|ai\.credit|storage\.bytes|active|suspended|requested|approved|revoked|expired|project:read|usage:read|billing:write|read projects|2030-01|Example ticket|Show local date and time picker|\b(Day|Month|Year|Hours|Minutes|AM\/PM)\b/g;

export const ORG_FIELD = '#tenants-request-org';
export const PROJECTS = '#tenants-request-projects';
export const REASON = '#tenants-request-reason';
export const SUBMIT = 'ops-tenant-request-form button[type="submit"]';
export const OPEN_FIELD = '#tenants-open-id';

const banner = (page: Page, tone: string) => page.locator(`ops-banner [data-tone="${tone}"]`);
const organization = (page: Page) => page.locator('ops-tenant-organization');

export async function openTenants(page: Page, locale: Locale, org?: string): Promise<void> {
  await page.goto(consolePath(locale, org ? `tenants/${org}` : 'tenants'));
  await expect(page.locator(SUBMIT)).toBeVisible();
}

export async function fillRequest(page: Page): Promise<void> {
  await page.locator(ORG_FIELD).fill(ORG_A);
  await page.locator(PROJECTS).fill(PROJECT);
  await page.locator(REASON).fill('Example ticket');
}

/** The organization under an approved grant, with what that grant reads on screen. */
async function granted(
  page: Page,
  mock: TenantsMock,
  locale: Locale,
  scopes: readonly string[],
): Promise<void> {
  mock.grants = [mockGrant(1, ORG_A, scopes)];
  await openTenants(page, locale, ORG_A);
  await expect(organization(page).locator('[data-org-access]')).toBeVisible();
}

async function refusedRequest(
  page: Page,
  mock: TenantsMock,
  locale: Locale,
  status: number,
  code: string,
): Promise<void> {
  await openTenants(page, locale);
  mock.script('file', refuse(status, code));
  await fillRequest(page);
  await page.locator(SUBMIT).click();
  await expect(
    page.locator('ops-tenant-request-form [aria-invalid="true"], ops-banner').first(),
  ).toBeVisible();
}

export const TENANT_STATES: readonly TenantState[] = [
  {
    id: 'tenants-default',
    prototype: 'default',
    async drive(page, _mock, _operator, locale) {
      await openTenants(page, locale);
      await expect(page.locator('ops-tenant-directory tbody tr')).toHaveCount(2);
    },
  },
  {
    id: 'tenants-loading',
    prototype: 'loading',
    async drive(page, mock, _operator, locale) {
      mock.script('orgs', { kind: 'hold' });
      await page.goto(consolePath(locale, 'tenants'));
      await expect(page.locator('app-loading-pattern')).toBeVisible();
    },
  },
  {
    id: 'tenants-empty',
    prototype: 'empty',
    async drive(page, mock, _operator, locale) {
      mock.orgs = [];
      await openTenants(page, locale);
      await expect(page.locator('ops-tenant-directory tbody')).toHaveCount(0);
    },
  },
  {
    id: 'tenants-error',
    prototype: 'error',
    async drive(page, mock, _operator, locale) {
      mock.script('orgs', refuse(503, 'unavailable'));
      await openTenants(page, locale);
      await expect(banner(page, 'destructive')).toBeVisible();
    },
  },
  {
    id: 'tenants-success',
    prototype: 'success',
    async drive(page, _mock, _operator, locale) {
      await openTenants(page, locale);
      await fillRequest(page);
      await page.locator(SUBMIT).click();
      await expect(banner(page, 'success').locator('h2')).toBeFocused();
    },
  },
  {
    id: 'tenants-invalid',
    prototype: 'invalid',
    async drive(page, mock, _operator, locale) {
      await refusedRequest(page, mock, locale, 422, 'secret_value_detected');
      await expect(page.locator(REASON)).toHaveValue('Example ticket');
    },
  },
  {
    id: 'tenants-incomplete',
    async drive(page, _mock, _operator, locale) {
      await openTenants(page, locale);
      await page.locator(SUBMIT).click();
      await expect(page.locator('#tenants-request-errors')).toBeFocused();
    },
  },
  {
    id: 'tenants-too-many',
    drive: (page, mock, _operator, locale) =>
      refusedRequest(page, mock, locale, 409, 'too_many_open_requests'),
  },
  {
    id: 'tenants-refused',
    prototype: 'refused',
    async drive(page, _mock, _operator, locale) {
      await openTenants(page, locale, ORG_A);
      await expect(organization(page).locator('[data-tone="destructive"]')).toBeVisible();
    },
  },
  {
    id: 'tenants-pending',
    prototype: 'pending',
    async drive(page, mock, _operator, locale) {
      mock.grants = [mockGrant(1, ORG_A, ['project:read'], 'requested', 19)];
      await openTenants(page, locale, ORG_A);
      await expect(organization(page).locator('[data-tone="warning"]')).toBeVisible();
    },
  },
  {
    id: 'tenants-granted',
    prototype: 'granted',
    async drive(page, mock, _operator, locale) {
      await granted(page, mock, locale, ['project:read', 'usage:read']);
      await expect(organization(page)).toContainText('example-project');
      await expect(organization(page)).toContainText(/1[.,]200/);
    },
  },
  {
    id: 'tenants-granted-read',
    prototype: 'granted-read',
    async drive(page, mock, _operator, locale) {
      await granted(page, mock, locale, ['project:read']);
      await expect(organization(page)).toContainText('example-project');
    },
  },
  {
    id: 'tenants-granted-usage',
    async drive(page, mock, _operator, locale) {
      await granted(page, mock, locale, ['usage:read']);
      await expect(organization(page).locator('dd').first()).toBeVisible();
    },
  },
  {
    id: 'tenants-usage-unavailable',
    async drive(page, mock, _operator, locale) {
      mock.script('usage', refuse(503, 'unavailable'));
      await granted(page, mock, locale, ['usage:read']);
      await expect(organization(page).locator('[data-tone="destructive"]')).toBeVisible();
    },
  },
  {
    id: 'tenants-grant-expired',
    prototype: 'grant-expired',
    async drive(page, mock, operator, locale) {
      // Ends before the session would: six minutes, against thirty of idleness.
      mock.grants = [mockGrant(1, ORG_A, ['usage:read'], 'approved', 0.1)];
      await openTenants(page, locale, ORG_A);
      await expect(organization(page).locator('dd').first()).toBeVisible();
      await operator.elapse(7 * 60_000);
      await expect(organization(page).locator('[data-tone="warning"] h2')).toBeFocused();
    },
  },
  {
    id: 'tenants-expired',
    prototype: 'expired',
    async drive(page, mock, operator, locale) {
      await openTenants(page, locale);
      operator.endSession();
      mock.script('mine', refuse(401, 'unauthenticated'));
      await page.locator('ops-tenant-requests button').first().click();
      await expect(banner(page, 'warning').locator('h2')).toBeFocused();
      await expect(page.locator('ops-tenant-directory')).toHaveCount(0);
    },
  },
  {
    id: 'tenants-relinquished',
    async drive(page, mock, _operator, locale) {
      await granted(page, mock, locale, ['usage:read']);
      await page.locator('ops-tenant-requests li button').click();
      await expect(page.locator('ops-tenant-requests [data-tone="success"] h2')).toBeFocused();
    },
  },
];
