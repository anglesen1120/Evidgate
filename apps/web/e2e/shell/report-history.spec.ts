import { expect, test } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  expectNoHorizontalScroll,
  expectWholeWords,
  NO_AUTHORING,
  READER,
  REPORT_ID,
  reportsPath,
  variant,
} from './report.support';
import { LOCALES, seedStoredTheme, THEMES } from './support';

test('lists the newest reports first, pages through them and opens one', async ({ page }) => {
  await page.goto(reportsPath('en'));
  const links = page.locator('[data-report-link]');
  await expect(links).toHaveCount(20);
  await expect(page.locator('[data-new-report]')).toBeVisible();

  await page.locator('app-data-table-pager [data-page="next"]').click();
  await expect(links).toHaveCount(4);

  await page.locator('app-data-table-pager [data-page="previous"]').click();
  await expect(links).toHaveCount(20);
  await page.locator('[data-report-view]').first().click();
  await expect(page).toHaveURL(/\/authoring\/reports\/b7140000-0000-4000-9000-[0-9a-f]{12}/);
  await expect(page.locator('app-report-document-view')).toBeVisible();
});

test('shows the loading state while the list is pending', async ({ page }) => {
  await page.goto(reportsPath('en', '', [variant('listTestReports', 'loading')]));
  await expect(page.locator('app-report-history-page app-loading-pattern')).toBeVisible();
  await expect(page.locator('[data-report-link]')).toHaveCount(0);
});

test('offers the first report from an empty list, but not to a reader', async ({ page }) => {
  await page.goto(reportsPath('en', '', [variant('listTestReports', 'empty')]));
  const empty = page.locator('app-empty-pattern');
  await expect(empty.getByRole('button')).toBeVisible();
  await empty.getByRole('button').click();
  await expect(page).toHaveURL(/\/authoring\/reports\/new/);

  await page.goto(reportsPath('en', '', [variant('listTestReports', 'empty'), READER]));
  await expect(empty).toBeVisible();
  await expect(empty.getByRole('button')).toHaveCount(0);
});

test('a reader sees the list without a create action', async ({ page }) => {
  await page.goto(reportsPath('en', '', [READER]));
  await expect(page.locator('[data-report-link]')).toHaveCount(20);
  await expect(page.locator('[data-new-report]')).toHaveCount(0);
  await expect(page.locator('app-inline-feedback [data-tone="info"]')).toBeVisible();
});

test('a failed read offers a retry after the announced wait', async ({ page }) => {
  await page.goto(reportsPath('en', '', [variant('listTestReports', 'unavailable')]));
  await expect(page.locator('app-report-history-page app-retry-after')).toBeVisible();
  await expect(page.locator('[data-report-link]')).toHaveCount(0);
});

for (const [name, queries] of [
  ['a session without authoring:read', [NO_AUTHORING]],
  ['a refused list', [variant('listTestReports', 'forbidden')]],
] as const) {
  test(`${name} is shown the forbidden state`, async ({ page }) => {
    await page.goto(reportsPath('en', '', queries));
    await expect(page.locator('app-forbidden-pattern')).toBeVisible();
    await expect(page.locator('[data-report-link]')).toHaveCount(0);
  });
}

test('an expired session goes to sign-in and keeps the address', async ({ page }) => {
  await page.goto(reportsPath('en', '', [variant('listTestReports', 'unauthenticated')]));
  await expect(page).toHaveURL(/\/en\/login\?reason=expired&returnUrl=.*reports/);
});

test('speaks Vietnamese', async ({ page }) => {
  await page.goto(reportsPath('vi'));
  await expect(page.locator('html')).toHaveAttribute('lang', 'vi');
  await expect(page.locator('#main-content h1')).toHaveText('Báo cáo kiểm thử');
  await expect(page.locator('[data-new-report]')).toHaveText('Báo cáo mới');
  await expect(page.locator('[data-report-link]')).toHaveCount(20);
});

for (const locale of LOCALES) {
  test(`keeps words whole in the list and the report tables (${locale})`, async ({ page }) => {
    for (const width of [1440, 1280, 768]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(reportsPath(locale));
      await expect(page.locator('[data-report-link]')).toHaveCount(20);
      await expectWholeWords(page, `report history ${locale} ${width}`);
      await page.goto(reportsPath(locale, `/${REPORT_ID}`));
      await expect(page.locator('[data-report-section]')).toHaveCount(4);
      for (const testCase of await page.locator('[data-report-case]').all()) await testCase.click();
      await expectWholeWords(page, `report view ${locale} ${width}`);
    }
  });
}

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    test(`has no axe violations (${locale}, ${theme})`, async ({ page }) => {
      await seedStoredTheme(page, theme);
      await page.goto(reportsPath(locale));
      await expect(page.locator('[data-report-link]')).toHaveCount(20);
      await expectNoA11yViolations(page, `report history ${locale} ${theme}`);
      await page.goto(reportsPath(locale, `/${REPORT_ID}`));
      await expect(page.locator('app-report-document-view')).toBeVisible();
      await expectNoA11yViolations(page, `report view ${locale} ${theme}`);
    });
  }

  test(`fits a 390px screen (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(reportsPath(locale));
    await expect(page.locator('[data-report-view]').first()).toBeVisible();
    await expect(page.locator('[data-new-report]')).toHaveCount(0);
    await expectNoHorizontalScroll(page, `report history ${locale}`);
  });
}
