import { readFile } from 'node:fs/promises';
import { expect, test, type Page } from '@playwright/test';
import {
  expectNoHorizontalScroll,
  MARKUP_REPORT_ID,
  NO_AUTHORING,
  READER,
  REPORT_ID,
  reportsPath,
  UNKNOWN_REPORT_ID,
  variant,
} from './report.support';
import { LOCALES } from './support';

const FORMATS = ['xlsx', 'docx', 'pdf'] as const;

function open(page: Page, reportId: string, queries: readonly string[] = []) {
  return page.goto(reportsPath('en', `/${reportId}`, queries));
}

const button = (page: Page, format: string) => page.locator(`#report-download-${format}`);

test('renders every section and expands a test case', async ({ page }) => {
  await open(page, REPORT_ID);
  const sections = page.locator('[data-report-section]');
  await expect(sections).toHaveCount(4);
  expect(
    await sections.evaluateAll((list) =>
      list.map((section) => section.getAttribute('data-report-section')),
    ),
  ).toEqual(['test_plan', 'test_cases', 'traceability', 'execution']);

  const testCase = page.locator('[data-report-case]').first();
  await expect(testCase).toHaveAttribute('aria-expanded', 'false');
  await testCase.click();
  await expect(testCase).toHaveAttribute('aria-expanded', 'true');
});

test('the section links move focus to the section without reloading', async ({ page }) => {
  await open(page, REPORT_ID);
  await expect(page.locator('[data-report-section]')).toHaveCount(4);
  await page.locator('app-report-document-view nav a').last().click();
  await expect(page.locator('#report-section-execution')).toBeFocused();
  await expect(page).toHaveURL(new RegExp(`/reports/${REPORT_ID}$`));
});

for (const format of FORMATS) {
  test(`downloads the ${format} file under the server's name`, async ({ page }) => {
    await open(page, REPORT_ID);
    const saved = page.waitForEvent('download');
    await button(page, format).click();
    const download = await saved;
    expect(download.suggestedFilename()).toBe(`test-report-${REPORT_ID}.${format}`);
    expect(await readFile(await download.path(), 'latin1')).toContain(REPORT_ID);
  });
}

test('a refused PDF explains the limit and offers the other formats', async ({ page }) => {
  await open(page, REPORT_ID, [variant('downloadTestReport', 'pdf-limit-exceeded')]);
  await button(page, 'pdf').click();
  const notice = page.locator('app-report-download-notice [data-tone]');
  await expect(notice).toHaveAttribute('data-tone', 'warning');
  await expect(notice.getByRole('button')).toHaveCount(2);
});

test('a refused download is shown and nothing is saved', async ({ page }) => {
  let saved = 0;
  page.on('download', () => (saved += 1));
  await open(page, REPORT_ID, [variant('downloadTestReport', 'unrenderable')]);
  await button(page, 'xlsx').click();
  await expect(page.locator('app-report-download-notice [data-tone]')).toHaveAttribute(
    'data-tone',
    'destructive',
  );
  expect(saved).toBe(0);
});

test('guards the other formats while one download is pending', async ({ page }) => {
  await open(page, REPORT_ID, [variant('downloadTestReport', 'loading')]);
  await button(page, 'xlsx').click();
  await expect(button(page, 'xlsx')).toHaveAttribute('aria-busy', 'true');
  await expect(button(page, 'docx')).toHaveAttribute('aria-disabled', 'true');
});

test('a reader views and downloads but cannot create', async ({ page }) => {
  await open(page, REPORT_ID, [READER]);
  await expect(page.locator('app-report-document-view')).toBeVisible();
  const saved = page.waitForEvent('download');
  await button(page, 'pdf').click();
  expect((await saved).suggestedFilename()).toBe(`test-report-${REPORT_ID}.pdf`);

  await page.goto(reportsPath('en', '/new', [READER]));
  await expect(page.locator('app-forbidden-pattern')).toBeVisible();
  await expect(page.locator('app-report-builder-form')).toHaveCount(0);
});

test('shows markup-like report text as text', async ({ page }) => {
  await open(page, MARKUP_REPORT_ID);
  const body = page.locator('[data-report-body]');
  await expect(body).toContainText('Smoke checkout <b>only</b>');
  await expect(body).toContainText('Checkout <b>x</b> renders as text');
  await expect(body.locator('b')).toHaveCount(0);
});

test('shows the loading state while the report is pending', async ({ page }) => {
  await open(page, REPORT_ID, [variant('getTestReport', 'loading')]);
  await expect(page.locator('app-report-view-page app-loading-pattern')).toBeVisible();
  await expect(button(page, 'pdf')).toHaveCount(0);
});

test('a failed read offers a retry and no download', async ({ page }) => {
  await open(page, REPORT_ID, [variant('getTestReport', 'unavailable')]);
  await expect(page.locator('app-report-view-page app-retry-after')).toBeVisible();
  await expect(button(page, 'pdf')).toHaveCount(0);
});

test('an unknown report is not found', async ({ page }) => {
  await open(page, UNKNOWN_REPORT_ID);
  await expect(page.locator('app-not-found-pattern')).toBeVisible();
  await expect(button(page, 'pdf')).toHaveCount(0);
});

for (const [name, queries] of [
  ['a session without authoring:read', [NO_AUTHORING]],
  ['a refused read', [variant('getTestReport', 'forbidden')]],
] as const) {
  test(`${name} is shown the forbidden state`, async ({ page }) => {
    await open(page, REPORT_ID, queries);
    await expect(page.locator('app-forbidden-pattern')).toBeVisible();
    await expect(button(page, 'pdf')).toHaveCount(0);
  });
}

test('an expired session goes to sign-in and keeps the address', async ({ page }) => {
  await open(page, REPORT_ID, [variant('getTestReport', 'unauthenticated')]);
  await expect(page).toHaveURL(/\/en\/login\?reason=expired&returnUrl=.*reports/);
});

test('speaks Vietnamese', async ({ page }) => {
  await page.goto(reportsPath('vi', `/${REPORT_ID}`));
  await expect(page.locator('#main-content h1')).toHaveText('Báo cáo kiểm thử');
  await expect(page.locator('app-report-document-view nav')).toHaveAttribute(
    'aria-label',
    'Các phần của báo cáo',
  );
});

for (const locale of LOCALES) {
  test(`fits a 390px screen with every case open and a refused download (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(
      reportsPath(locale, `/${REPORT_ID}`, [variant('downloadTestReport', 'pdf-limit-exceeded')]),
    );
    await expect(page.locator('[data-report-section]')).toHaveCount(4);
    await expectNoHorizontalScroll(page, `report view ${locale}`);
    for (const testCase of await page.locator('[data-report-case]').all()) await testCase.click();
    await button(page, 'pdf').click();
    await expect(page.locator('app-report-download-notice [data-tone]')).toBeVisible();
    await expectNoHorizontalScroll(page, `report view with cases open ${locale}`);
  });
}
