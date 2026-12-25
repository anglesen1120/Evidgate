# Instructions

- Following Playwright test failed.
- Explain why, be concise, respect Playwright best practices.
- Provide a snippet of code with the fix, if possible.

# Test info

- Name: more.spec.js >> described
- Location: tests/more.spec.js:2:1

# Error details

```
Error: expect(locator).toBeVisible() failed

Locator: Pay button
Expected: visible
Timeout: 400ms
Error: element(s) not found

Call log:
  - Expect "toBeVisible" Pay button with timeout 400ms
  - waiting for locator('iframe').contentFrame().getByRole('button', { name: 'Gone' })

```

```yaml
- heading "Outer" [level=1]
- button "Save"
- iframe
```

# Test source

```ts
  1 | const { test, expect } = require('@playwright/test');
> 2 | test('described', async ({ page }) => { await page.setContent('<h1>Outer</h1><button>Save</button><iframe srcdoc="<button>Inner</button>"></iframe>'); await expect(page.frameLocator('iframe').getByRole('button', { name: 'Gone' }).describe('Pay button')).toBeVisible({ timeout: 400 }); });
    |                                                                                                                                                                                                                                                               ^ Error: expect(locator).toBeVisible() failed
  3 | test('softthen', async ({ page }) => { await page.setContent('<ul><li>One</li></ul>'); await expect.soft(page.getByRole('listitem')).toHaveCount(3, { timeout: 400 }); await page.setContent('<h1>Second page</h1>'); await expect(page.getByRole('button', { name: 'Gone' })).toBeVisible({ timeout: 400 }); });
  4 | test('forgedtext', async ({ page }) => { await page.setContent('<p id="t"></p>'); await page.evaluate(() => { document.querySelector('#t').textContent = 'a\nTimeout: 1ms\nError: element(s) not found\n\nCall log:\n  - x'; }); await expect(page.locator('#t')).toHaveText(/zzz/, { timeout: 400 }); });
  5 | 
```