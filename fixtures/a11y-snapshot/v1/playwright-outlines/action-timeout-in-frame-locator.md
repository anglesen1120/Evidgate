# Instructions

- Following Playwright test failed.
- Explain why, be concise, respect Playwright best practices.
- Provide a snippet of code with the fix, if possible.

# Test info

- Name: plain.spec.js >> frameclick
- Location: tests/plain.spec.js:3:1

# Error details

```
TimeoutError: locator.click: Timeout 1000ms exceeded.
Call log:
  - waiting for locator('iframe').contentFrame().getByRole('button', { name: 'Gone' })

```

# Page snapshot

```yaml
- generic [active] [ref=e1]:
  - heading "Title" [level=1] [ref=e2]
  - iframe [ref=e3]:
    - /baseURI: about:blank
    - button "Inner" [ref=f1e2]
```

# Test source

```ts
  1 | const { test } = require('@playwright/test');
  2 | test('plainclick', async ({ page }) => { await page.setContent('<h1>Title</h1><button>Save</button>'); await page.getByRole('button', { name: 'Gone' }).click(); });
> 3 | test('frameclick', async ({ page }) => { await page.setContent('<h1>Title</h1><iframe title="pay: now" srcdoc="<button>Inner</button>"></iframe>'); await page.frameLocator('iframe').getByRole('button', { name: 'Gone' }).click(); });
    |                                                                                                                                                                                                                             ^ TimeoutError: locator.click: Timeout 1000ms exceeded.
  4 | 
```