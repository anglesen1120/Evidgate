// What the manual-run screens' layout owes the person using them: a focused field is never under
// the sticky result bar, the bar lets go of short viewports, the summary headings keep their words
// whole, and arriving on a run lands on its title.
import { expect, test, type Page } from '@playwright/test';
import { grant, openList, openRun, runPath, RUN } from './manual-runs.support';

const SIZES = [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
  { width: 720, height: 450 },
] as const;

const NOTE = '#manual-run-note';

/** Rests the note where a pinned bar covers it, without moving focus to it. */
async function putNoteBehindBar(page: Page, from: string): Promise<void> {
  await page.evaluate(
    ([note, start]) => {
      document.querySelector<HTMLElement>(start)?.focus({ preventScroll: true });
      const field = document.querySelector(note)?.getBoundingClientRect();
      const bar = document.querySelector('[data-bar]')?.getBoundingClientRect();
      if (field && bar) window.scrollBy(0, field.top - (bar.top - 12));
    },
    [NOTE, from] as const,
  );
}

/** Whether both edges of the note are the topmost thing where they are drawn. */
function noteIsClear(page: Page): Promise<boolean> {
  return page.locator(NOTE).evaluate((note) => {
    const box = note.getBoundingClientRect();
    return [box.top + 2, box.bottom - 2].every(
      (y) => document.elementFromPoint(box.left + box.width / 2, y) === note,
    );
  });
}

for (const size of SIZES) {
  test(`${size.width}x${size.height}: the note is clear of the result bar by Tab and by N`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await openRun(page, 'en', RUN.open, [grant('write')], 1);

    await putNoteBehindBar(page, '[data-add-files]');
    await page.keyboard.press('Shift+Tab');
    await expect(page.locator(NOTE)).toBeFocused();
    await expect.poll(() => noteIsClear(page)).toBe(true);

    await putNoteBehindBar(page, '[data-case-heading]');
    await page.keyboard.press('n');
    await expect(page.locator(NOTE)).toBeFocused();
    await expect.poll(() => noteIsClear(page)).toBe(true);
  });
}

test('320x256: the result bar stays in the page flow', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 256 });
  await openRun(page, 'vi', RUN.open, [grant('write')], 1);

  await expect(page.locator('[data-bar]')).toHaveCSS('position', 'static');
});

test('the summary column headings break between words only', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(`${runPath('en', RUN.open, [grant('write')])}&view=summary`);
  await expect(page.locator('[data-summary-nodes] th').last()).toBeVisible();

  const broken = await page.locator('app-manual-run-summary th').evaluateAll((cells) =>
    cells.flatMap((cell) => {
      const walker = document.createTreeWalker(cell, NodeFilter.SHOW_TEXT);
      const split: string[] = [];
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        for (const word of (node.textContent ?? '').matchAll(/\S+/g)) {
          const range = document.createRange();
          range.setStart(node, word.index);
          range.setEnd(node, word.index + word[0].length);
          if (range.getClientRects().length > 1) split.push(word[0]);
        }
      }
      return split;
    }),
  );

  expect(broken).toEqual([]);
});

test('arriving on a run from the list lands on its title', async ({ page }) => {
  await openList(page, 'en');
  await page.locator('[data-run-link]').first().focus();
  await page.keyboard.press('Enter');

  await expect(page.locator('[data-case-heading]')).toBeVisible();
  await expect(page.locator('#main-content h1')).toBeFocused();
});
