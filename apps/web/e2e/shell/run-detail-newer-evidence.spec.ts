// A run can freeze evidence that no evaluation covers yet. The page says so once, on every tab, and
// says nothing when the shown decision covers the newest revision.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { runDetailPath, type RunDetailAddress } from './run-detail.support';
import { LOCALES, seedStoredTheme, THEMES } from './support';
import { doubleTextSize } from './text-size.support';

const NOTICE = {
  en: 'Newer evidence revision 3 is not evaluated yet; this decision covers revision 2.',
  vi: 'Phiên bản bằng chứng 3 (mới hơn) chưa được đánh giá; quyết định này dựa trên phiên bản 2.',
} as const;

async function open(page: Page, address: RunDetailAddress): Promise<void> {
  await page.goto(runDetailPath(address));
  await expect(page.locator('app-run-detail-page')).toHaveAttribute(
    'data-run-detail-status',
    'ready',
  );
}

const notice = (page: Page) => page.locator('[data-run-newer-evidence]');

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    test(`shows one notice on every tab (${locale} ${theme})`, async ({ page }) => {
      await seedStoredTheme(page, theme);
      await open(page, { locale, decision: 'newer-evidence' });
      for (const tab of ['attempts', 'evidence', 'decision', 'context']) {
        await page.locator(`[data-run-tab="${tab}"]`).click();
        await expect(notice(page)).toHaveCount(1);
        await expect(notice(page)).toBeVisible();
        await expect(notice(page)).toContainText(NOTICE[locale]);
      }
      await expectNoA11yViolations(page, `run newer evidence ${locale} ${theme}`);
    });
  }
}

test('shows no notice when the decision covers the newest revision', async ({ page }) => {
  await open(page, { tab: 'decision', decision: 'evaluated-pass' });
  await expect(page.locator('app-decision-view')).toBeVisible();
  await expect(notice(page)).toHaveCount(0);
});

test('the notice never scrolls the page sideways at 390px, text 200% too', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await open(page, { decision: 'newer-evidence' });
  await expect(notice(page)).toBeVisible();
  await doubleTextSize(page);
  await expect
    .poll(() =>
      page.evaluate(
        () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
      ),
    )
    .toBeLessThanOrEqual(0);
});
