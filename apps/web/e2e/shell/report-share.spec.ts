import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  expectNoHorizontalScroll,
  READER,
  REPORT_ID,
  reportsPath,
  variant,
} from './report.support';
import { localePath, LOCALES, seedStoredTheme, type ShellLocale } from './support';

/** The fixture backend's stable link to the seeded report; built from parts, as it is there. */
const LIVE_TOKEN = ['evg', 'share', 'wellknown000', 'fixturewellknown'.repeat(3).slice(0, 43)].join(
  '_',
);
/** A session that reads authoring and may change the project, so it manages share links. */
const WRITER = '?fixture.variant.listPermissions=ai-settings-write';
const NOT_AVAILABLE = {
  en: 'This report is not available',
  vi: 'Báo cáo này không khả dụng',
} as const;

const sharedPath = (locale: ShellLocale, token: string, query = ''): string =>
  `${localePath(locale, '/shared/report')}${query}#${token}`;

/** The public page has no shell, so the shell's overflow gate does not apply to it. */
async function expectNoSidewaysScroll(page: Page, context: string): Promise<void> {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow, `horizontal overflow on ${context}`).toBe(0);
}

for (const locale of LOCALES) {
  test(`a live link shows the frozen report with no way into the product (${locale})`, async ({
    page,
  }) => {
    const requested: URL[] = [];
    page.on('request', (request) => requested.push(new URL(request.url())));
    await page.goto(sharedPath(locale, LIVE_TOKEN));

    await expect(page.locator('[data-report-section]')).toHaveCount(4);
    await expect(page.locator('[data-shared-expires]')).toBeVisible();
    await expect(page.locator('a[href]')).toHaveCount(0);
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex');
    await expect(page.locator('meta[name="referrer"]')).toHaveAttribute('content', 'no-referrer');
    const origin = new URL(page.url()).origin;
    expect(
      requested.filter((url) => url.protocol.startsWith('http') && url.origin !== origin),
    ).toEqual([]);

    await page.locator('app-report-document-view nav button').last().click();
    await expect(page.locator('#report-section-execution')).toBeFocused();
    await expect(page).toHaveURL(new RegExp(`/shared/report#${LIVE_TOKEN}$`));
    await expectNoA11yViolations(page, `shared report ${locale}`);

    await page.reload();
    await expect(page.locator('[data-report-section]')).toHaveCount(4);
  });

  test(`a link that does not work reads the same whatever is wrong with it (${locale})`, async ({
    page,
  }) => {
    for (const token of ['', 'evg_share_unknown000000_nothing']) {
      await page.goto(sharedPath(locale, token));
      await expect(page.locator('app-empty-pattern h2')).toHaveText(NOT_AVAILABLE[locale]);
      await expect(page.locator('main button, main a[href]')).toHaveCount(0);
    }
    await expectNoA11yViolations(page, `unavailable link ${locale}`);
  });

  test(`a writer issues a link, sees it once and revokes it (${locale})`, async ({ page }) => {
    await page.goto(reportsPath(locale, `/${REPORT_ID}`, [WRITER]));
    await page.locator('[data-share-new]').click();
    await expect(page.locator('[data-share-disclosure]')).toBeVisible();
    await expectNoA11yViolations(page, `share dialog ${locale}`);

    await page.locator('[data-share-submit]').click();
    const link = page.getByTestId('reveal-value');
    await expect(link).toHaveValue(/\/(en|vi)\/shared\/report#evg_share_/);
    await expectNoA11yViolations(page, `share link ${locale}`);
    await page.getByTestId('reveal-dismiss').click();
    await expect(page.locator('[data-share-create-dialog]')).toHaveCount(0);
    await expect(page.locator('[data-share-new]')).toBeFocused();
    await expect(page.locator('[data-share-row]')).toHaveCount(1);

    await page.locator('[data-share-revoke]').click();
    await page.locator('[data-share-confirm]').click();
    await expect(page.locator('[data-share-revoke-dialog]')).toHaveCount(0);
    await expect(page.locator('[data-share-revoke]')).toHaveCount(0);
    await expect(page.locator('#report-share-title')).toBeFocused();
  });
}

test('a reader without project write sees no share control', async ({ page }) => {
  await page.goto(reportsPath('en', `/${REPORT_ID}`, [READER]));
  await expect(page.locator('app-report-document-view')).toBeVisible();
  await expect(page.locator('app-report-share')).toHaveCount(0);
});

for (const [name, operation] of [
  ['rate limited', 'rate-limited'],
  ['unavailable', 'unavailable'],
] as const) {
  test(`a public read that is ${name} offers a retry`, async ({ page }) => {
    await page.goto(sharedPath('en', LIVE_TOKEN, variant('getSharedTestReport', operation)));
    await expect(page.locator('app-shared-report-page app-retry-after')).toBeVisible();
    await expect(page.locator('[data-report-body]')).toHaveCount(0);
  });
}

for (const theme of ['light', 'dark'] as const) {
  test(`both screens fit a narrow screen (${theme})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await seedStoredTheme(page, theme);

    await page.goto(sharedPath('vi', LIVE_TOKEN));
    await expect(page.locator('[data-report-section]')).toHaveCount(4);
    await expectNoSidewaysScroll(page, `shared report ${theme}`);
    await expectNoA11yViolations(page, `narrow shared report ${theme}`);

    await page.goto(
      reportsPath('vi', `/${REPORT_ID}`, [WRITER, variant('listTestReportShares', 'statuses')]),
    );
    await expect(page.locator('[data-share-row]')).toHaveCount(3);
    await expect(page.locator('[data-share-new], [data-share-revoke]')).toHaveCount(0);
    await expectNoHorizontalScroll(page, `share links ${theme}`);
  });
}
