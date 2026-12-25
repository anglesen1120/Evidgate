import { expect, test } from '@playwright/test';

import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

const queue = (locale: ShellLocale, overrides: readonly string[] = []) =>
  withVariants(
    localePath(locale, `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/pending-changes`),
    overrides,
  );

for (const locale of LOCALES) {
  for (const width of [1440, 390]) {
    test(`the queue pager is inset from the card edge (${locale}, ${width})`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(queue(locale));
      const range = page.locator('.queue-panel app-data-table-pager .page-range');
      await expect(range).toBeVisible();
      const [card, text] = await Promise.all([
        page.locator('.queue-panel').boundingBox(),
        range.boundingBox(),
      ]);
      if (!card || !text) throw new Error('Missing pager geometry.');
      expect(text.x - card.x).toBeGreaterThanOrEqual(12);
      expect(card.y + card.height - (text.y + text.height)).toBeGreaterThanOrEqual(8);
    });
  }

  for (const [state, variant] of [
    ['loading', '?fixture.latency=3000'],
    ['error', '?fixture.variant.listAuthoringChanges=unavailable'],
  ] as const) {
    test(`Apply stays visible, disabled and explained while the queue is in ${state} (${locale})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(queue(locale, [variant]));
      const apply = page.locator('[data-pending-apply]');
      // The shell's own reads are delayed too, so the header arrives first and late.
      await expect(apply).toBeVisible({ timeout: 30_000 });
      await expect(apply).toBeDisabled();
      await expect(apply).toHaveAttribute('aria-describedby', 'pending-apply-explanation');
      await expect(page.locator('#pending-apply-explanation')).toBeVisible();
    });
  }

  test(`a narrow screen gives no reason for the Apply it does not offer (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(queue(locale, ['?fixture.variant.listAuthoringChanges=unavailable']));
    await expect(page.locator('app-desktop-required-notice')).toBeVisible();
    await expect(page.locator('app-error-pattern').first()).toBeVisible();
    await expect(page.locator('[data-pending-apply]')).toHaveCount(0);
    await expect(page.locator('#pending-apply-explanation')).toHaveCount(0);
  });

  test(`a queue that does not exist offers no Apply and no wait for it (${locale})`, async ({
    page,
  }) => {
    await page.goto(queue(locale, ['?fixture.variant.listAuthoringChanges=not_found']));
    await expect(page.locator('app-error-pattern, app-not-found-pattern').first()).toBeVisible();
    await expect(page.locator('[data-pending-apply]')).toHaveCount(0);
    await expect(page.locator('#pending-apply-explanation')).toHaveCount(0);
  });

  test(`a narrow screen locks the selection and says why (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(queue(locale));
    const boxes = page.locator('.queue-panel').getByRole('checkbox');
    await expect(boxes).toHaveCount(5);
    for (const box of await boxes.all()) await expect(box).toBeDisabled();
    await expect(page.locator('#pending-select-narrow')).toBeVisible();
  });

  test(`the apply confirmation states what it does not publish (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(queue(locale));
    await page.locator('[data-pending-apply]').click();
    const note = page.getByRole('alertdialog').locator('[data-pending-scope-note]');
    await note.scrollIntoViewIfNeeded();
    await expect(note).toBeInViewport();
  });

  test(`a failed latest-version read says so without blocking the queue (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(queue(locale, ['?fixture.variant.listAuthoringVersions=unavailable']));
    await expect(page.locator('[data-pending-last-version-failed]')).toBeVisible();
    await expect(page.locator('[data-pending-apply]')).toBeEnabled();
  });

  test(`a dismissed conflict can be reopened and its banner sits above the counts (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(queue(locale, ['?fixture.variant.applyAuthoringChanges=stale']));
    await page.locator('[data-pending-apply]').click();
    await page.locator('[data-pending-confirm]').click();
    const dialog = page.getByRole('dialog');
    await expect(dialog).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(dialog).toHaveCount(0);
    const review = page.locator('[data-pending-review-conflict]');
    const [banner, counts] = await Promise.all([
      review.boundingBox(),
      page.locator('.scope-counts').boundingBox(),
    ]);
    if (!banner || !counts) throw new Error('Missing banner geometry.');
    expect(banner.y + banner.height).toBeLessThanOrEqual(counts.y);
    await review.click();
    await expect(dialog).toBeVisible();
  });
}
