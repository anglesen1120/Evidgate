// The tenants screen in the built console: each state once, the main ones in every width, theme and
// language, the keyboard path, and the zoom equivalents. `TENANT_SHOTS` names a folder for
// screenshots.
import { expect, test, type BrowserContext, type Page } from '@playwright/test';

import {
  expectSoundScreen,
  screenStrings,
  sidewaysOverflow,
  unreachable,
  untranslated,
  watchProblems,
} from './checks';
import { OperatorMock } from './operator-mock';
import type { Locale } from './states';
import { mockGrant, ORG_A, ORG_B, TenantsMock } from './tenants-mock';
import {
  fillRequest,
  OPEN_FIELD,
  openTenants,
  REASON,
  SUBMIT,
  TENANT_DATA,
  TENANT_STATES,
  type TenantState,
} from './tenants-states';

const WIDTHS = [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
];
const ZOOMS = [
  { zoom: '200%', width: 720, height: 450 },
  { zoom: '400%', width: 360, height: 225 },
];
const THEMES = ['light', 'dark'] as const;
const MAIN = ['tenants-default', 'tenants-granted', 'tenants-pending', 'tenants-invalid'];
const SHOTS = process.env['TENANT_SHOTS'];

async function install(page: Page) {
  const operator = await OperatorMock.install(page);
  const tenants = await TenantsMock.install(page);
  return { operator, tenants };
}

async function render(context: BrowserContext, state: TenantState, locale: Locale) {
  const page: Page = await context.newPage();
  const problems = await watchProblems(page);
  const { operator, tenants } = await install(page);
  await state.drive(page, tenants, operator, locale);
  await expect(page.locator('html')).toHaveAttribute('lang', locale);
  return { page, problems };
}

async function shoot(page: Page, name: string): Promise<void> {
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/${name}.png`, fullPage: true });
}

const withoutData = (strings: readonly string[]) =>
  strings.map((text) => text.replace(TENANT_DATA, '').trim()).filter(Boolean);

test('an organization is opened and a request filed from the keyboard', async ({ page }) => {
  const problems = await watchProblems(page);
  await install(page);
  await openTenants(page, 'en');

  await page.locator(OPEN_FIELD).focus();
  await page.keyboard.type(ORG_B);
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(new RegExp(`/tenants/${ORG_B}$`));
  await expect(page.getByRole('heading', { name: 'Organization …0000000000a2' })).toBeFocused();

  const usage = page.getByRole('button', { name: 'Request usage access' });
  await usage.focus();
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('Organization id', { exact: true })).toBeFocused();
  await expect(page.getByLabel('Organization id', { exact: true })).toHaveValue(ORG_B);
  await page.locator(REASON).focus();
  await page.keyboard.type('Example ticket');
  await page.locator(SUBMIT).focus();
  await page.keyboard.press('Enter');

  await expect(page.locator('ops-banner [data-tone="success"] h2')).toBeFocused();
  expect(problems).toEqual([]);
});

test('a waiting request turns into access without a reload, and is given back', async ({
  page,
}) => {
  const { tenants } = await install(page);
  await openTenants(page, 'en', ORG_A);
  await fillRequest(page);
  await page.locator(SUBMIT).click();
  const organization = page.locator('ops-tenant-organization');
  await expect(organization).toContainText('Waiting for the administrator');

  tenants.grants = [mockGrant(9, ORG_A, ['project:read'])];
  await page.clock.fastForward(10_000);
  await expect(organization).toContainText('example-project');
  await expect(page.locator('header [data-support-access]')).toContainText('…0000000000a1');

  const relinquish = page.getByRole('button', {
    name: 'Relinquish access to organization ending …0000000000a1',
  });
  await relinquish.focus();
  await page.keyboard.press('Enter');

  await expect(page.locator('ops-tenant-requests [data-tone="success"] h2')).toBeFocused();
  await expect(organization).not.toContainText('example-project');
  await expect(page.locator('header [data-support-access]')).toHaveCount(0);
});

test('nothing about an organization reaches the address, storage or the console', async ({
  page,
}) => {
  const printed: string[] = [];
  page.on('console', (message) => printed.push(message.text()));
  const { tenants } = await install(page);
  tenants.grants = [mockGrant(1, ORG_A, ['usage:read'])];
  await openTenants(page, 'en', ORG_A);
  await expect(page.locator('ops-tenant-organization dd').first()).toBeVisible();
  await page.locator(REASON).fill('Example ticket');

  const url = new URL(page.url());
  expect(url.search + url.hash).toBe('');
  const stored = await page.evaluate(() => JSON.stringify([localStorage, sessionStorage]));
  for (const value of [ORG_A, 'Example ticket', '00000000e001']) {
    expect(stored).not.toContain(value);
    expect(printed.join('\n')).not.toContain(value);
  }
});

for (const state of TENANT_STATES) {
  const main = MAIN.includes(state.id);
  for (const size of main ? WIDTHS : WIDTHS.slice(0, 1)) {
    for (const theme of main ? THEMES : THEMES.slice(0, 1)) {
      test(`${state.id} at ${size.width}, ${theme}`, async ({ browser, baseURL }) => {
        const context = await browser.newContext({
          ...(baseURL === undefined ? {} : { baseURL }),
          viewport: size,
          colorScheme: theme,
        });
        const strings = { en: [] as string[], vi: [] as string[] };
        for (const locale of ['en', 'vi'] as const) {
          const { page, problems } = await render(context, state, locale);
          strings[locale] = withoutData(await screenStrings(page));
          await shoot(page, `${state.id}-${size.width}-${theme}-${locale}`);
          await expectSoundScreen(page, problems, `${state.id} ${locale} ${theme}`);
          await page.close();
        }
        expect(untranslated(strings.en, strings.vi), 'English left on the vi bundle').toEqual([]);
        await context.close();
      });
    }
  }

  for (const size of ZOOMS) {
    test(`${state.id} stays usable at ${size.zoom}`, async ({ browser, baseURL }) => {
      const context = await browser.newContext({
        ...(baseURL === undefined ? {} : { baseURL }),
        viewport: size,
      });
      for (const locale of ['en', 'vi'] as const) {
        const { page, problems } = await render(context, state, locale);
        expect(await sidewaysOverflow(page), `${locale}: sideways overflow`).toBeLessThanOrEqual(0);
        expect(await unreachable(page), `${locale}: unreachable`).toEqual([]);
        expect(problems).toEqual([]);
        await page.close();
      }
      await context.close();
    });
  }
}
