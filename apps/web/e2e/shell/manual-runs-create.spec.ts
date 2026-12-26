// Failed create keeps every entered value; a successful create reports the cases left out.
import { expect, test } from '@playwright/test';
import {
  chooseByKeyboard,
  ENV_REVISION,
  expectFocus,
  grant,
  openCreate,
  variant,
  withReleases,
  newRunPath,
} from './manual-runs.support';

test('a refused create keeps name, label, selection, environment and release', async ({ page }) => {
  const grants = [grant('write'), variant('createManualRun', 'invalid')];
  await page.goto(withReleases(newRunPath('en', grants)));
  await page.locator('#manual-run-name').fill('Checkout pass refused');
  await page.locator('#manual-run-build').fill('storefront 2026.12.4');
  await chooseByKeyboard(page, '#manual-run-mode', 0);
  const boxes = page.locator('app-report-picker-list [role="checkbox"]');
  await expect(boxes.first()).toBeVisible();
  await boxes.first().focus();
  await page.keyboard.press('Space');
  await page.locator('#manual-run-environment').fill(ENV_REVISION);
  // "No release" is first, then the active releases by name.
  await chooseByKeyboard(page, '#manual-run-release', 1);
  await expect(page.locator('#manual-run-release')).toContainText('Storefront release');

  await page.locator('[data-start]').focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#manual-run-environment-result')).toContainText('staging');
  await page.locator('[data-start]').focus();
  await page.keyboard.press('Enter');

  await expect(page.locator('#manual-run-selection-error')).toContainText(
    'No approved case in this selection, or more than 500. Nothing was created.',
  );
  await expect(page.locator('#manual-run-name')).toHaveValue('Checkout pass refused');
  await expect(page.locator('#manual-run-build')).toHaveValue('storefront 2026.12.4');
  await expect(page.locator('#manual-run-environment')).toHaveValue(ENV_REVISION);
  await expect(page.locator('#manual-run-release')).toContainText('Storefront release');
  await expect(boxes.first()).toHaveAttribute('aria-checked', 'true');
  await expect(page.locator('[data-created]')).toHaveCount(0);
});

test('a created run shows how many cases were left out and why', async ({ page }) => {
  await openCreate(page, 'en', [grant('write')]);
  await page.locator('#manual-run-name').fill('Checkout pass exclusions');
  await page.locator('#manual-run-build').fill('storefront 2026.12.4');
  await chooseByKeyboard(page, '#manual-run-mode', 0);
  const boxes = page.locator('app-report-picker-list [role="checkbox"]');
  await expect(boxes.first()).toBeVisible();
  await boxes.first().focus();
  await page.keyboard.press('Space');

  await page.locator('[data-start]').focus();
  await page.keyboard.press('Enter');

  await expect(page.locator('[data-created]')).toContainText(
    'Run started with 4 cases. Left out: 1 retired, 1 not approved.',
  );
  await expectFocus(page, '[data-created]');
});
