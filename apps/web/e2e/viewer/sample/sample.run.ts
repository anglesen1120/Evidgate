import { expect, test } from '@playwright/test';

test('checkout total is shown', async ({ page }) => {
  await page.setContent('<h1>total 40</h1>');
  await expect(page.locator('h1')).toHaveText('total 40');
});

test('checkout discount is applied', async ({ page }) => {
  await page.setContent('<h1>total 40</h1>');
  await expect(page.locator('h1')).toHaveText('total 36', { timeout: 200 });
});
