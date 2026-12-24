// S789 G1: the server answers all seven quota counters, one of them not measured. No fixture variant
// carries that many, so the fixture backend's usage answer is replaced in the served bundle.
import { expect, test, type Page } from '@playwright/test';
import { LOCALES, ORG_ACME, SETTINGS_ADMIN_GRANTS, localePath, withVariants } from './support';

const PANEL = 'app-quota-panel';
const RESPOND = /(\n\s*respond\(request, status, body, headers, latencyMs\) \{\n)/;

const SEVEN_COUNTERS = {
  period: '2026-11',
  project: null,
  next_cursor: null,
  metrics: [
    ['results', 1_250_000, 2_000_000],
    ['artifact_gb_month', 48_250, 100_000],
    ['egress_gb', null, null],
    ['ai_tokens', 1_250_000_000, 5_000_000_000],
    ['support_hours', 12, 40],
    ['runner_minutes', 184_000, 600_000],
    ['device_minutes', 9_600, 12_000],
  ].map(([metric, used, limit]) => ({
    metric,
    scope: 'tenant',
    used,
    limit,
    warned_at: null,
    blocked_at: null,
    retry_after_seconds: null,
    unavailable_reason: used === null ? 'no producer' : null,
    projects: [],
    projects_status: { blocked_count: 0, warned_count: 0 },
  })),
};

async function serveSevenCounters(page: Page): Promise<void> {
  await page.route(/\/main[^/]*\.js$/, async (route) => {
    const response = await route.fetch();
    const source = await response.text();
    if (!RESPOND.test(source)) throw new Error('the fixture backend respond() was not found');
    await route.fulfill({
      response,
      body: source.replace(
        RESPOND,
        (head) =>
          `${head}if (status === 200 && request.urlWithParams.includes('/usage/summary')) body = ${JSON.stringify(SEVEN_COUNTERS)};\n`,
      ),
    });
  });
}

/** Cells per visual row, and every word of the strip that a line break cuts in two. */
async function stripGeometry(page: Page): Promise<{ rows: number[]; cut: string[] }> {
  return page.locator(`${PANEL} app-settings-page-counts`).evaluate((strip) => {
    const rows = new Map<number, number>();
    for (const cell of strip.querySelectorAll('[data-page-count]')) {
      const top = Math.round(cell.getBoundingClientRect().top);
      rows.set(top, (rows.get(top) ?? 0) + 1);
    }
    const cut: string[] = [];
    const walker = document.createTreeWalker(strip, NodeFilter.SHOW_TEXT);
    const range = document.createRange();
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      if (node.parentElement?.closest('.sr-only')) continue;
      // A break after a space or a hyphen is an ordinary one; anywhere else it splits a word.
      for (const word of (node.textContent ?? '').matchAll(/[^\s-]+-?/g)) {
        range.setStart(node, word.index);
        range.setEnd(node, word.index + word[0].length);
        const tops = [...range.getClientRects()].map((rect) => Math.round(rect.top));
        if (new Set(tops).size > 1) cut.push(word[0]);
      }
    }
    return { rows: [...rows.values()], cut };
  });
}

for (const locale of LOCALES) {
  for (const [width, rows] of [
    [1440, [4, 3]],
    [900, [2, 2, 2, 1]],
    [390, [2, 2, 2, 1]],
  ] as const) {
    test(`seven quota counters wrap without cutting a word at ${width}px (${locale})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      await serveSevenCounters(page);
      await page.goto(
        withVariants(localePath(locale, `/orgs/${ORG_ACME}/settings/quota-retention`), [
          SETTINGS_ADMIN_GRANTS,
        ]),
      );
      await expect(page.locator(`${PANEL} [data-quota-metric]`)).toHaveCount(7);
      await page.evaluate(() => document.fonts.ready);

      expect(await stripGeometry(page)).toEqual({ rows: [...rows], cut: [] });
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
        true,
      );
    });
  }
}
