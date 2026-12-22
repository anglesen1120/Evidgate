// Narrow and failed-read states of onboarding step 2, and the open-bugs block of a catalog case.
// - step 2 at 390px in vi/en with an active connection: no horizontal scroll and axe clean
// - step 2 failed connection read: choices stay usable, documents only selected, no writes
// - catalog case view open-bugs block: renders the linked bug, keyboard picker, 390px reflow
// - catalog case view open-bugs block: axe clean in both locales
import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import { fixtureWrites } from './onboarding-connection-support';
import { enterMainByKeyboard, tabUntil } from './onboarding-keyboard';
import {
  ENABLE_GRANTS_TOGGLE,
  expectCurrentStep,
  nextButton,
  onboardingPath,
  seedQueryWith,
  shell,
  trackerConnectionsToggle,
} from './onboarding-support';
import {
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  localePath,
  waitForDialogAnimations,
  withVariant,
  withVariants,
  type ShellLocale,
} from './support';

async function pageOverflow(page: Page): Promise<number> {
  return page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
}

async function openStep2ByKeyboard(page: Page): Promise<void> {
  await enterMainByKeyboard(page);
  await tabUntil(page, '[data-testid="onboarding-back"]', 40);
  await page.keyboard.press('Enter');
  await expectCurrentStep(page, 2);
}

function catalogViewUrl(locale: ShellLocale): string {
  const path = localePath(
    locale,
    `/dev/catalog-list/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`,
  );
  return withVariants(path, [
    '?fixture.variant.listCases=ok',
    '?fixture.variant.listPermissions=catalog-owner',
    '?fixture.variant.listMemberships=ok',
    '?fixture.variant.updateCase=ok',
    '?limit=50',
  ]);
}

async function openFirstCaseView(page: Page, locale: ShellLocale): Promise<void> {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto(catalogViewUrl(locale));
  const row = page.locator('app-case-list-table [data-row-id]').first();
  await row.locator('[data-catalog-view]').click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.locator('#catalog-record-title')).toBeFocused();
  await waitForDialogAnimations(page, '[role="dialog"]');
  await expect(dialog.locator('[data-open-bugs]')).toBeVisible();
  await expect(dialog.locator('[data-bug="PAY-481"]')).toBeVisible();
}

test.describe('onboarding step 2 — narrow and failed-read states', () => {
  for (const locale of LOCALES) {
    test(`step 2 at 390px with a connected Jira is axe clean with no horizontal scroll — ${locale}`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 390, height: 844 });
      const query = seedQueryWith('onboarding-project', [
        ENABLE_GRANTS_TOGGLE,
        trackerConnectionsToggle('jira-active'),
      ]);
      await page.goto(withVariant(onboardingPath(locale), query));
      await expect(shell(page)).toBeVisible();
      await expectCurrentStep(page, 3);
      await openStep2ByKeyboard(page);
      await expect(page.getByTestId('onboarding-work-source')).toBeVisible();
      await expect(page.locator('[data-source-state="active"]')).toHaveCount(1);
      expect(await pageOverflow(page)).toBeLessThanOrEqual(1);
      await expectNoA11yViolations(page, `step 2 390 ${locale}`);
    });
  }

  test('a failed connection read leaves documents only usable and can continue', async ({
    page,
  }) => {
    const query = seedQueryWith('onboarding-project', [
      ENABLE_GRANTS_TOGGLE,
      trackerConnectionsToggle('unavailable'),
    ]);
    await page.goto(withVariant(onboardingPath('en'), query));
    await expect(shell(page)).toBeVisible();
    await expectCurrentStep(page, 3);
    await openStep2ByKeyboard(page);

    await expect(page.getByTestId('onboarding-source-error')).toBeVisible();
    await expect(page.getByTestId('onboarding-source-documents')).toBeChecked();
    await expect(page.getByTestId('onboarding-source-loading')).not.toContainText('Checking');
    await expect(page.getByTestId('onboarding-source-retry')).toBeVisible();

    // The choice group stays operable by keyboard after the failed read.
    await tabUntil(page, '[data-testid="onboarding-source-documents"]', 80);
    await page.keyboard.press('ArrowUp');
    await expect(page.getByTestId('onboarding-source-linear')).toBeChecked();
    await expect(nextButton(page)).toBeEnabled();
    expect(await fixtureWrites(page), 'visiting step 2 in the failed-read state wrote').toEqual([]);
    // Next still moves the wizard off the failed read without a write.
    await tabUntil(page, '[data-testid="onboarding-next"]', 80);
    await page.keyboard.press('Enter');
    await expectCurrentStep(page, 3);
    expect(await fixtureWrites(page), 'leaving step 2 in the failed-read state wrote').toEqual([]);
  });
});

test.describe('catalog case open-bugs block', () => {
  for (const locale of LOCALES) {
    test(`renders the linked bug, opens the picker by keyboard, closes on Escape and fits 390px — ${locale}`, async ({
      page,
    }) => {
      await openFirstCaseView(page, locale);
      const dialog = page.getByRole('dialog');
      const block = dialog.locator('[data-open-bugs]');
      await expect(block.locator('h3')).toHaveText(locale === 'vi' ? 'Lỗi đang mở' : 'Open bugs');
      await expect(block).toContainText('PAY-481');

      await tabUntil(page, '[data-open-bugs-link]', 80);
      await page.keyboard.press('Enter');
      const picker = dialog.locator('[data-bug-picker]');
      await expect(picker).toBeVisible();
      await expect(picker.locator('input[type="search"]')).toBeFocused();
      await expect(picker.locator('[data-candidate="PAY-481"]')).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(picker).toHaveCount(0);
      await expect(dialog.locator('[data-open-bugs-link]')).toBeFocused();

      await page.setViewportSize({ width: 390, height: 844 });
      await expect(dialog.locator('[data-bug-narrow]')).toBeVisible();
      expect(await pageOverflow(page)).toBeLessThanOrEqual(1);
      const dialogOverflow = await dialog.evaluate((el) => el.scrollWidth - el.clientWidth);
      expect(dialogOverflow).toBeLessThanOrEqual(1);
    });

    test(`open-bugs block is axe clean — ${locale}`, async ({ page }) => {
      await openFirstCaseView(page, locale);
      const dialog = page.getByRole('dialog');
      // The record dialog scrolls; axe treats below-fold content as hidden, so scroll the block in.
      await dialog.locator('[data-open-bugs]').scrollIntoViewIfNeeded();
      await expect(dialog.locator('[data-bug="PAY-481"] a')).toBeVisible();
      await expectNoA11yViolations(page, `catalog case open bugs ${locale}`);
    });
  }
});
