import { expect, test, type Page } from '@playwright/test';
import { FIXTURE_REQUEST_LOG } from '../../src/app/core/dev-fixtures/fixture-request-log';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  LOCALES,
  ORG_ACME,
  THEMES,
  USAGE_READ_GRANTS,
  localePath,
  seedStoredTheme,
  withVariants,
  type ShellLocale,
} from './support';

const PAGE = 'app-usage-credits-page';
const CREDIT_READ = `/orgs/${ORG_ACME}/ai-credit`;

const TITLE = { en: 'Usage and AI credits', vi: 'Mức sử dụng và tín dụng AI' } as const;

function usagePath(locale: ShellLocale, variant = 'ok'): string {
  return withVariants(localePath(locale, `/orgs/${ORG_ACME}/usage`), [
    USAGE_READ_GRANTS,
    `?fixture.variant.getAiCredit=${variant}`,
  ]);
}

async function ready(page: Page): Promise<void> {
  await expect(page.locator(PAGE)).toHaveAttribute('data-usage-phase', 'ready');
}

/** How many requests the in-process fixture backend handled whose address contains `part`. */
async function requestCount(page: Page, part: string): Promise<number> {
  return page.evaluate(
    ({ key, part }) => (window[key] ?? []).filter((call) => call.url.includes(part)).length,
    { key: FIXTURE_REQUEST_LOG, part },
  );
}

for (const locale of LOCALES) {
  test.describe(`Usage and AI credits (${locale})`, () => {
    test('shows the balance, the month and the usage by action and project', async ({ page }) => {
      await page.goto(usagePath(locale));
      await ready(page);

      await expect(page.locator(`${PAGE} h1`)).toHaveText(TITLE[locale]);
      await expect(page.locator('[data-credit-fact="balance"] dd')).toHaveText(
        /^\s*1[.,\s\u00a0]?240\s*$/,
      );
      await expect(page.locator('[data-credit-fact="spent"] dd')).toHaveText(/^\s*637[.,]5\s*$/);
      const actions = page.locator('[data-usage-action]');
      await expect(actions).toContainText(locale === 'vi' ? 'Danh sách kiểm tra' : 'Checklist');
      await expect(actions).toContainText(locale === 'vi' ? 'Dịch' : 'Translate');
      await expect(actions).not.toContainText(locale === 'vi' ? 'Tạo lại' : 'Rebuild');
      await expect(page.locator('[data-usage-project]')).toContainText('Storefront');
    });

    test('reads again when the refresh control is activated from the keyboard', async ({
      page,
    }) => {
      await page.goto(usagePath(locale));
      await ready(page);
      expect(await requestCount(page, CREDIT_READ)).toBe(1);

      const refresh = page.locator('[data-usage-refresh]');
      await refresh.focus();
      await expect(refresh).toBeFocused();
      await page.keyboard.press('Enter');

      await expect.poll(() => requestCount(page, CREDIT_READ)).toBe(2);
      await ready(page);
    });

    for (const theme of THEMES) {
      test(`fits 390px and passes the accessibility scan in ${theme}`, async ({ page }) => {
        await seedStoredTheme(page, theme);
        await page.setViewportSize({ width: 390, height: 844 });
        await page.goto(usagePath(locale, 'unmetered'));
        await ready(page);

        expect(
          await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
        ).toBe(true);
        await expectNoA11yViolations(page, `usage ${locale} ${theme} 390px`);
      });
    }

    test('reads a missing account as unavailable, never as zero', async ({ page }) => {
      await page.goto(usagePath(locale, 'no-account'));
      await ready(page);

      await expect(page.locator('[data-usage-no-account]')).toBeVisible();
      await expect(page.locator('[data-credit-fact]')).toHaveCount(0);
      await expect(page.locator('[data-usage-action]')).toHaveCount(0);
      await expectNoA11yViolations(page, `usage ${locale} no account`);
    });

    test('notes a confirmed zero balance', async ({ page }) => {
      await page.goto(usagePath(locale, 'zero'));
      await ready(page);

      await expect(page.locator('[data-credit-fact="balance"] dd')).toHaveText(/^\s*0\s*$/);
      await expect(page.locator('[data-usage-exhausted]')).toBeVisible();
    });

    test('says an empty month has no usage', async ({ page }) => {
      await page.goto(usagePath(locale, 'empty'));
      await ready(page);

      await expect(page.locator('[data-usage-project] [data-usage-empty]')).toBeVisible();
    });

    test('shows the wait for a rate limit and the pattern for a missing organization', async ({
      page,
    }) => {
      await page.goto(usagePath(locale, 'rate-limited'));
      await expect(page.locator(`${PAGE} app-retry-after`)).toBeVisible();

      await page.goto(usagePath(locale, 'not-found'));
      await expect(page.locator(`${PAGE} app-not-found-pattern`)).toBeVisible();
      await expect(page.locator('[data-credit-fact]')).toHaveCount(0);
    });

    test('offers a retry when the service is unavailable', async ({ page }) => {
      await page.goto(usagePath(locale, 'unavailable'));

      await expect(page.locator(`${PAGE} app-error-pattern button`)).toBeEnabled();
    });

    test('lands on the forbidden page when the read answers 403', async ({ page }) => {
      await page.goto(usagePath(locale, 'forbidden'));

      await expect.poll(() => new URL(page.url()).pathname).toBe(localePath(locale, '/forbidden'));
    });

    test('refuses a caller without usage:read before any credit request', async ({ page }) => {
      await page.goto(localePath(locale, `/orgs/${ORG_ACME}/usage`));

      await expect.poll(() => new URL(page.url()).pathname).toBe(localePath(locale, '/forbidden'));
      await expect(page.locator('app-forbidden-pattern')).toBeVisible();
      expect(await requestCount(page, CREDIT_READ)).toBe(0);
    });

    test('shows no quota badge and reads no quota counters in this phase', async ({ page }) => {
      await page.goto(usagePath(locale));
      await ready(page);

      await expect(page.locator('app-quota-badge')).toHaveCount(0);
      expect(await requestCount(page, '/usage/summary')).toBe(0);
    });
  });
}
