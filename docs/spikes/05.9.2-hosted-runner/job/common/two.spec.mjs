import { expect, test } from '@playwright/test';

test('the target page renders', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading')).toHaveText('Evidgate spike target');
  await page.screenshot({ path: '/work/results/one.png' });
});

test('the target answers a click', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('button', { name: 'Ask' }).click();
  await expect(page.locator('#answer')).toHaveText('forty-two');
  await page.screenshot({ path: '/work/results/two.png' });
});
