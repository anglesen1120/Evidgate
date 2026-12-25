# Instructions

- Following Playwright test failed.
- Explain why, be concise, respect Playwright best practices.
- Provide a snippet of code with the fix, if possible.

# Test info

- Name: scope.spec.js >> framelocator
- Location: tests/scope.spec.js:8:1

# Error details

```
Error: expect(locator).toBeVisible() failed

Locator: locator('iframe').contentFrame().getByRole('button', { name: 'Gone' })
Expected: visible
Timeout: 400ms
Error: element(s) not found

Call log:
  - Expect "toBeVisible" locator('iframe').contentFrame().getByRole('button', { name: 'Gone' }) with timeout 400ms
  - waiting for locator('iframe').contentFrame().getByRole('button', { name: 'Gone' })

```

```yaml
- heading "Title" [level=1]
- button "Save"
- paragraph: "Error: element(s) not found more"
- iframe
```

# Test source

```ts
  1  | const { test, expect } = require('@playwright/test');
  2  | const PAGE = '<h1>Title</h1><button>Save</button><p id="hidden" style="display:none">x</p><p id="t">Error: element(s) not found\nmore</p><iframe srcdoc="<button>Inner</button>"></iframe>';
  3  | test.beforeEach(async ({ page }) => { await page.setContent(PAGE); });
  4  | test('notfound', async ({ page }) => { await expect(page.getByRole('button', { name: 'Gone' })).toBeVisible(); });
  5  | test('notfound-text', async ({ page }) => { await expect(page.locator('#nope')).toHaveText('x'); });
  6  | test('found-text', async ({ page }) => { await expect(page.locator('#t')).toHaveText('Error: element(s) not found\nother'); });
  7  | test('found-hidden', async ({ page }) => { await expect(page.locator('#hidden')).toBeVisible(); });
> 8  | test('framelocator', async ({ page }) => { await expect(page.frameLocator('iframe').getByRole('button', { name: 'Gone' })).toBeVisible(); });
     |                                                                                                                            ^ Error: expect(locator).toBeVisible() failed
  9  | test('contentframe', async ({ page }) => { await expect(page.locator('iframe').contentFrame().getByRole('button', { name: 'Gone' })).toBeVisible(); });
  10 | test('frameobject', async ({ page }) => { await expect(page.frames()[1].getByRole('button', { name: 'Gone' })).toBeVisible(); });
  11 | test('message', async ({ page }) => { await expect(page.getByRole('button', { name: 'Gone' }), 'my note').toBeVisible(); });
  12 | test('title', async ({ page }) => { await expect(page).toHaveTitle('zzz'); });
  13 | test('click', async ({ page }) => { await page.getByRole('button', { name: 'Gone' }).click(); });
  14 | test('soft', async ({ page }) => { await expect.soft(page.locator('#t')).toHaveText('y'); await expect.soft(page.getByRole('button', { name: 'Gone' })).toBeVisible(); });
  15 | 
```