import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  createFromFirstItem,
  expectNoHorizontalScroll,
  NO_AUTHORING,
  reportsPath,
  variant,
} from './report.support';
import { LOCALES, seedStoredTheme, THEMES } from './support';

/** The job runs pending, running, then its outcome, two seconds apart. */
const JOB_TIMEOUT = 20_000;

async function open(page: Page, queries: readonly string[] = []): Promise<void> {
  await page.goto(reportsPath('en', '/new', queries));
  await expect(page.locator('app-report-builder-form')).toBeVisible();
}

async function chooseRequirements(page: Page): Promise<void> {
  await page.locator('#report-builder-scope').click();
  await page.getByRole('option').nth(1).click();
  await expect(page.locator('[data-children-note]')).toBeVisible();
}

for (const scope of ['feature nodes', 'requirements'] as const) {
  test(`builds a report from ${scope} and opens it`, async ({ page }) => {
    await open(page);
    if (scope === 'requirements') await chooseRequirements(page);
    await createFromFirstItem(page);
    const openReport = page.locator('[data-open]');
    await expect(openReport).toBeVisible({ timeout: JOB_TIMEOUT });
    await openReport.click();
    await expect(page.locator('app-report-document-view')).toBeVisible();
    await expect(page.locator('app-report-view-page dl dd').nth(1)).toHaveText(
      scope === 'requirements' ? 'Requirements' : 'Feature nodes',
    );
  });
}

test('an empty selection is refused before anything is sent', async ({ page }) => {
  await open(page);
  await page.locator('[data-create]').click();
  await expect(page.locator('#report-builder-errors')).toBeVisible();
  await expect(page).not.toHaveURL(/[?&]job=/);
});

for (const [name, reason, action] of [
  ['report_too_large', 'too large', '[data-change]'],
  ['build_failed', 'could not be built', '[data-try-again]'],
] as const) {
  test(`a job that fails with ${name} says why and offers no report`, async ({ page }) => {
    await open(page, [variant('createTestReport', name)]);
    await createFromFirstItem(page);
    const state = page.locator('[data-job-state]');
    await expect(state).toContainText(reason, { timeout: JOB_TIMEOUT });
    await expect(state.locator('[data-tone]')).toHaveAttribute('data-tone', 'destructive');
    await expect(page.locator(action)).toBeVisible();
    await expect(page.locator('[data-open]')).toHaveCount(0);
    await expect(page.locator('[id^="report-download-"]')).toHaveCount(0);
  });
}

test('a refused request stays on the form and keeps the selection', async ({ page }) => {
  await open(page, [variant('createTestReport', 'conflict')]);
  await page.locator('app-report-picker-list [role="checkbox"]').first().click();
  await page.locator('[data-create]').click();
  await expect(page.locator('[data-submit-failure]')).toBeVisible();
  await expect(page.locator('app-report-picker-list [role="checkbox"]').first()).toBeChecked();
  await expect(page).not.toHaveURL(/[?&]job=/);
});

test('marks the button busy while the request is pending', async ({ page }) => {
  await open(page, [variant('createTestReport', 'loading')]);
  await page.locator('app-report-picker-list [role="checkbox"]').first().click();
  await page.locator('[data-create]').click();
  await expect(page.locator('[data-create]')).toHaveAttribute('aria-busy', 'true');
});

test('a poll that fails is explained and can be repeated', async ({ page }) => {
  await open(page, [variant('getTestReportJob', 'unavailable')]);
  await createFromFirstItem(page);
  await expect(page.locator('[data-poll-error]')).toBeVisible({ timeout: JOB_TIMEOUT });
  await expect(page.locator('[data-open]')).toHaveCount(0);
});

test('an unknown job is not found and leads back to the list', async ({ page }) => {
  await page.goto(reportsPath('en', '/new?job=b7150000-0000-4000-9000-0000000fffff'));
  await expect(page.locator('app-not-found-pattern')).toBeVisible();
  await page.locator('[data-back]').click();
  await expect(page.locator('app-report-history-page')).toBeVisible();
});

test('a session without authoring:read is shown the forbidden state', async ({ page }) => {
  await page.goto(reportsPath('en', '/new', [NO_AUTHORING]));
  await expect(page.locator('app-forbidden-pattern')).toBeVisible();
  await expect(page.locator('app-report-builder-form')).toHaveCount(0);
});

test('a refused create is shown the forbidden state', async ({ page }) => {
  await open(page, [variant('createTestReport', 'forbidden')]);
  await page.locator('app-report-picker-list [role="checkbox"]').first().click();
  await page.locator('[data-create]').click();
  await expect(page.locator('app-forbidden-pattern')).toBeVisible();
});

test('an expired session on submit goes to sign-in and keeps the address', async ({ page }) => {
  await open(page, [variant('createTestReport', 'unauthenticated')]);
  await page.locator('app-report-picker-list [role="checkbox"]').first().click();
  await page.locator('[data-create]').click();
  await expect(page).toHaveURL(/\/en\/login\?reason=expired&returnUrl=.*reports/);
});

test('speaks Vietnamese', async ({ page }) => {
  await page.goto(reportsPath('vi', '/new'));
  await expect(page.locator('#main-content h1')).toHaveText('Báo cáo mới');
  await expect(page.locator('[data-create]')).toHaveText('Tạo báo cáo');
});

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    test(`form and job have no axe violations (${locale}, ${theme})`, async ({ page }) => {
      await seedStoredTheme(page, theme);
      await page.goto(reportsPath(locale, '/new'));
      await expect(page.locator('app-report-picker-list [role="checkbox"]').first()).toBeVisible();
      await expectNoA11yViolations(page, `report builder ${locale} ${theme}`);
      await createFromFirstItem(page);
      await expect(page.locator('[data-job-state]')).toBeVisible({ timeout: JOB_TIMEOUT });
      await expectNoA11yViolations(page, `report job ${locale} ${theme}`);
      await expect(page.locator('[data-open]')).toBeVisible({ timeout: JOB_TIMEOUT });
      await expectNoA11yViolations(page, `finished report job ${locale} ${theme}`);
    });
  }

  test(`a 390px screen is told to use a desktop, without overflow (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(reportsPath(locale, '/new'));
    await expect(page.locator('app-desktop-required-notice')).toBeVisible();
    await expect(page.locator('app-report-builder-form')).toHaveCount(0);
    await expect(page.locator('[data-back]')).toBeVisible();
    await expectNoHorizontalScroll(page, `report builder ${locale}`);
  });

  test(`a failed job on a 390px screen says retrying needs a desktop (${locale})`, async ({
    page,
  }) => {
    await page.goto(reportsPath(locale, '/new', [variant('createTestReport', 'build_failed')]));
    await createFromFirstItem(page);
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(
      page.locator('app-report-job app-desktop-required-notice [role="note"]'),
    ).toBeVisible({ timeout: JOB_TIMEOUT });
    await expect(page.locator('[data-try-again]')).toHaveCount(0);
    await expectNoHorizontalScroll(page, `failed report job ${locale}`);
  });

  test(`a running job fits a 390px screen (${locale})`, async ({ page }) => {
    await page.goto(reportsPath(locale, '/new'));
    await createFromFirstItem(page);
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(page.locator('[data-job-state]')).toBeVisible({ timeout: JOB_TIMEOUT });
    await expectNoHorizontalScroll(page, `report job ${locale}`);
    await expect(page.locator('[data-open]')).toBeVisible({ timeout: JOB_TIMEOUT });
    await expectNoHorizontalScroll(page, `finished report job ${locale}`);
  });
}
