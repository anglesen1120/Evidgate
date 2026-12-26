// Every manual-run state driven once at desktop in light/en with axe and heading order.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  expectAnnounced,
  expectHeadingOrder,
  installDownloads,
  installUploads,
  pngFile,
  RUN,
  runPath,
  variant,
  withReleases,
  WORDS,
} from './manual-runs.support';
import { seedStoredTheme } from './support';
import { openClose, shot, startFreshRun, WRITE } from './manual-runs-matrix.support';
import { STATES } from './manual-runs-matrix.states';

/** States rendered by a shared pattern panel; the pattern's own h2 is the top heading. */
const PATTERN_ONLY = new Set([
  'list-forbidden',
  'create-forbidden',
  'run-forbidden',
  'run-not-found',
]);

/** The pattern panels carry no page h1; their levels must still never skip one. */
async function expectPatternHeadingOrder(page: Page, context: string): Promise<void> {
  const levels = await page
    .locator('#main-content')
    .evaluate((main) =>
      [...main.querySelectorAll('h1, h2, h3, h4, h5, h6')]
        .filter((heading) => heading.getBoundingClientRect().width > 0)
        .map((heading) => Number(heading.tagName.slice(1))),
    );
  expect(levels.length, `${context} has headings`).toBeGreaterThan(0);
  for (let index = 1; index < levels.length; index += 1) {
    expect(levels[index] ?? 9, `${context}: ${levels.join(',')}`).toBeLessThanOrEqual(
      (levels[index - 1] ?? 0) + 1,
    );
  }
}

test.describe('manual-run states at desktop, light, en', () => {
  for (const state of STATES) {
    test(`state ${state.id}`, async ({ page }) => {
      await installDownloads(page);
      await seedStoredTheme(page, 'light');
      await page.setViewportSize({ width: 1440, height: 900 });
      await state.open(page);
      await shot(page, `state-${state.id}`);
      if (PATTERN_ONLY.has(state.id)) await expectPatternHeadingOrder(page, state.id);
      else await expectHeadingOrder(page, state.id);
      await expectNoA11yViolations(page, state.id);
    });
  }

  test('an eleventh file is refused before any upload', async ({ page }) => {
    const { puts } = await installUploads(page);
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.open, WRITE, 5));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    const files = Array.from({ length: 11 }, (_, index) => pngFile(`many-${index}.png`));
    await page.locator('[data-file-input]').setInputFiles(files);
    await expect(page.locator('[data-file-limit]')).toContainText(WORDS.en.filesLimit);
    await expect(page.locator('[data-file]')).toHaveCount(10);
    await expect.poll(() => puts.length).toBe(10);
    await shot(page, 'state-file-limit');
    await expectHeadingOrder(page, 'file-limit');
    await expectNoA11yViolations(page, 'file-limit');
  });

  test('state close-no-results', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await startFreshRun(page);
    await openClose(page);
    await expect(page.locator('[data-close-no-results]')).toBeVisible();
    await shot(page, 'state-close-no-results');
    await expectNoA11yViolations(page, 'close-no-results');
  });

  test('state close-busy, then receipt', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.open, [...WRITE, variant('closeManualRun', 'slow')]));
    await openClose(page);
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-close-confirm]')).toHaveAttribute('aria-disabled', 'true');
    await shot(page, 'state-close-busy');
    await expectNoA11yViolations(page, 'close-busy');
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    await expectAnnounced(page, WORDS.en.closeDone);
  });

  test('state close-refused (draft release)', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.draftBound, WRITE));
    await openClose(page);
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-close-refused]')).toContainText(
      'The release is a draft. Nothing was closed.',
    );
    await shot(page, 'state-close-refused');
    await expectNoA11yViolations(page, 'close-refused');
  });

  test('a bind to a draft release is refused on the release field', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    // The picker offers active releases only; the refusal is the release turning draft after that.
    const grants = [...WRITE, variant('bindManualRunRelease', 'release-not-active')];
    await page.goto(withReleases(runPath('en', RUN.open, grants)));
    await page.locator('[data-change-release]').click();
    await expect(page.locator('[data-bind-dialog]')).toBeVisible();
    await page.locator('#manual-run-bind-release').click();
    await expect(page.getByRole('option', { name: /draft/ })).toHaveCount(0);
    await page.getByRole('option', { name: /^Storefront release/ }).click();
    await page.locator('[data-bind-confirm]').click();
    await expect(page.locator('[data-bind-dialog]')).toContainText(
      'This release is not active. Nothing changed.',
    );
    await expect(page.locator('[data-bind-failure]')).toHaveCount(0);
    await page.locator('[data-bind-cancel]').click();
  });

  test('state close-unknown, then retry', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.open, [...WRITE, variant('closeManualRun', 'lost-once')]));
    await openClose(page);
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-close-unknown]')).toBeVisible();
    await shot(page, 'state-close-unknown');
    await expectNoA11yViolations(page, 'close-unknown');
    await page.locator('[data-close-retry]').click();
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
  });
});
