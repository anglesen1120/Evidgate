// Shared pieces of the test-report browser specs: corpus ids, addresses and the two layout gates.
import { expect, type Page } from '@playwright/test';
import {
  LIMITED_GRANTS,
  localePath,
  NO_SETTINGS_GRANTS,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

/** Seeded reports: all sections; the second one carries markup-like text in its free text. */
export const REPORT_ID = 'b7140000-0000-4000-9000-000000000001';
export const MARKUP_REPORT_ID = 'b7140000-0000-4000-9000-000000000002';
export const UNKNOWN_REPORT_ID = 'b7140000-0000-4000-9000-0000000fffff';

/** Reads reports but may not create one. */
export const READER = LIMITED_GRANTS;
/** Holds no `authoring:read` at all. */
export const NO_AUTHORING = NO_SETTINGS_GRANTS;

export const variant = (operation: string, name: string): string =>
  `?fixture.variant.${operation}=${name}`;

export function reportsPath(
  locale: ShellLocale,
  suffix = '',
  queries: readonly string[] = [],
): string {
  return withVariants(
    localePath(locale, `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring/reports`) +
      suffix,
    queries,
  );
}

/** Nothing scrolls sideways, and no control hangs outside the viewport. */
export async function expectNoHorizontalScroll(page: Page, context: string): Promise<void> {
  await expect
    .poll(
      () =>
        page.evaluate(() => {
          const main = document.querySelector('#main-content');
          const controls = main?.querySelectorAll('a, button, input, textarea, [role="checkbox"]');
          return {
            page: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            main: main ? main.scrollWidth - main.clientWidth : -1,
            outside: [...(controls ?? [])]
              .filter((control) => {
                const box = control.getBoundingClientRect();
                return box.width > 1 && (box.right > innerWidth + 1 || box.left < -1);
              })
              .map((control) => control.outerHTML.slice(0, 120)),
          };
        }),
      { message: `horizontal overflow on ${context}` },
    )
    .toEqual({ page: 0, main: 0, outside: [] });
}

/** No word of a table header or cell is split across two lines. */
export async function expectWholeWords(page: Page, context: string): Promise<void> {
  const broken = await page.locator('#main-content').evaluate((main) => {
    const split: string[] = [];
    const cells = main.querySelectorAll('[role="columnheader"], [role="cell"]');
    for (const cell of cells) {
      const walker = document.createTreeWalker(cell, NodeFilter.SHOW_TEXT);
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        for (const word of (node.textContent ?? '').matchAll(/\S+/g)) {
          const range = document.createRange();
          range.setStart(node, word.index);
          range.setEnd(node, word.index + word[0].length);
          const lines = new Set([...range.getClientRects()].map((box) => Math.round(box.top)));
          if (lines.size > 1) split.push(word[0]);
        }
      }
    }
    return split;
  });
  expect(broken, `words split across lines on ${context}`).toEqual([]);
}

/** Picks the first selectable item of the current scope and sends the form. */
export async function createFromFirstItem(page: Page): Promise<void> {
  await page.locator('app-report-picker-list [role="checkbox"]').first().click();
  await page.locator('[data-create]').click();
  await expect(page).toHaveURL(/[?&]job=/);
}
