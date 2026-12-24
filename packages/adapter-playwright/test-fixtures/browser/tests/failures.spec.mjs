// Four real failures on a real page. The synthetic secrets below must never reach the spool:
// they are the typed text and the expected/received texts of the failing calls.
import { expect, test } from '@playwright/test';

test('missing button', async ({ page }) => {
  await page.setContent('<button>Save</button>');
  await page.getByRole('button', { name: 'Missing' }).click();
});

test('strict mode violation', async ({ page }) => {
  await page.setContent('<button>Save</button><button>Save</button>');
  await page.getByRole('button', { name: 'Save' }).click();
});

test('failed toHaveText', async ({ page }) => {
  await page.setContent('<h1 data-testid="title">received-text-zq</h1>');
  await expect(page.getByTestId('title')).toHaveText('expected-text-zq', { timeout: 500 });
});

test('fill with a typed value', async ({ page }) => {
  await page.setContent('<label>Name <input disabled></label>');
  await page.getByLabel('Name').fill('typed-text-zq', { timeout: 500 });
});
