// A failing test whose trace the viewer proofs open: a page with a stylesheet, an image, a console line and a
// request, so that every tab of the viewer has something to draw. The shop's address is a server of the proofs that
// records what reaches it: while recording, a route answers, so only the viewer could ever reach it.
import { expect, test } from '@playwright/test';

const SHOP = process.env['SAMPLE_SHOP'] ?? 'http://shop.test';
const PIXEL = Buffer.from('R0lGODlhAQABAAAAACwAAAAAAQABAAACAkQBADs=', 'base64');

test('checkout discount is applied', async ({ page }) => {
  await page.route(`${SHOP}/**`, async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/') {
      await route.fulfill({
        contentType: 'text/html',
        body: `<!doctype html><link rel="stylesheet" href="/shop.css"><h1>total 40</h1><img src="/logo.gif" alt="logo">
<script>console.log('cart ready'); fetch('/api/total').then((r) => r.json()).then((t) => console.info('total ' + t.total));</script>`,
      });
    } else if (path === '/shop.css') {
      await route.fulfill({ contentType: 'text/css', body: 'h1 { color: rgb(0, 128, 0); }' });
    } else if (path === '/logo.gif') {
      await route.fulfill({ contentType: 'image/gif', body: PIXEL });
    } else {
      await route.fulfill({ contentType: 'application/json', body: '{"total":40}' });
    }
  });

  await page.goto(`${SHOP}/`);
  await test.info().attach('receipt', { body: PIXEL, contentType: 'image/gif' });
  await expect(page.locator('h1')).toHaveText('total 36', { timeout: 500 });
});
