// Main state of each manual-run screen at 1440/768/390 x light/dark x en/vi without sideways
// scroll, and recording, attaching and closing at 390.
import { expect, test, type Page } from '@playwright/test';
import {
  expectAnnounced,
  installDownloads,
  installUploads,
  manualPath,
  newRunPath,
  openRun,
  RUN,
  runPath,
  STATUS,
  WORDS,
} from './manual-runs.support';
import { expectNoHorizontalScroll } from './report.support';
import {
  localePath,
  LOCALES,
  seedStoredTheme,
  THEMES,
  withVariants,
  type ShellLocale,
  type ShellTheme,
} from './support';
import {
  attach,
  openClose,
  pressResult,
  releasePath,
  shot,
  WRITE,
} from './manual-runs-matrix.support';

interface Main {
  readonly id: string;
  readonly open: (page: Page, locale: ShellLocale) => Promise<void>;
}

const MAIN: readonly Main[] = [
  {
    id: 'list',
    open: async (page, locale) => {
      await page.goto(manualPath(locale, '', WRITE));
      await expect(page.locator('app-data-table')).toBeVisible();
    },
  },
  {
    id: 'create',
    open: async (page, locale) => {
      await page.goto(newRunPath(locale, WRITE));
      await expect(page.locator('#manual-run-name')).toBeVisible();
    },
  },
  {
    id: 'open-run',
    open: async (page, locale) => {
      await page.goto(runPath(locale, RUN.open, WRITE));
      await expect(page.locator('[data-rail]').first()).toBeVisible();
    },
  },
  {
    id: 'open-run-case',
    open: async (page, locale) => {
      await openRun(page, locale, RUN.open, WRITE, 2);
      await expect(page.locator('[data-result-buttons]')).toBeVisible();
    },
  },
  {
    id: 'closed-run',
    open: async (page, locale) => {
      await page.goto(runPath(locale, RUN.closed, WRITE));
      await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    },
  },
  {
    id: 'summary',
    open: async (page, locale) => {
      await page.goto(manualPath(locale, `/${RUN.open}?view=summary`, WRITE));
      await expect(page.locator('[data-summary-requirements]')).toBeVisible();
    },
  },
  {
    id: 'close-dialog',
    open: async (page, locale) => {
      await page.goto(runPath(locale, RUN.open, WRITE));
      await expect(page.locator('[data-close-run]')).toBeVisible();
      await openClose(page);
    },
  },
  {
    id: 'report-builder',
    open: async (page, locale) => {
      await page.goto(withVariants(localePath(locale, releasePath(RUN.closed)), WRITE));
      await expect(page.locator('#main-content h1')).toBeVisible();
    },
  },
];

const WIDTHS = [
  { width: 1440, height: 900 },
  { width: 768, height: 1024 },
  { width: 390, height: 844 },
] as const;

test.describe('main states across widths, themes and languages', () => {
  for (const locale of LOCALES) {
    for (const theme of THEMES) {
      for (const size of WIDTHS) {
        for (const main of MAIN) {
          const label = `${main.id} ${size.width} ${theme} ${locale}`;
          test(`matrix ${label}`, async ({ page }) => {
            await installDownloads(page);
            await seedStoredTheme(page, theme satisfies ShellTheme);
            await page.setViewportSize(size);
            await main.open(page, locale);
            await expect(page.locator('html')).toHaveAttribute('lang', locale);
            await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
            await expectNoHorizontalScroll(page, label);
            await shot(page, `matrix-${main.id}-${size.width}-${theme}-${locale}`);
          });
        }
      }
    }
  }
});

test.describe('390 px: recording, attaching and closing', () => {
  test('record a result, attach a file and close the run', async ({ page }) => {
    const words = WORDS.en;
    await installUploads(page);
    await installDownloads(page);
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 390, height: 844 });
    await openRun(page, 'en', RUN.open, WRITE, 5);
    await expectNoHorizontalScroll(page, 'case view');
    await shot(page, 'phone-case-view');

    await pressResult(page, 'passed');
    await expectAnnounced(page, /Saved: Passed\./);
    await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
      STATUS.en.passed,
    );
    await expectNoHorizontalScroll(page, 'recorded');
    await shot(page, 'phone-recorded');

    await attach(page, 'phone-proof.png', 'ready');
    await expect(page.locator('[data-file-state]').first()).toContainText(words.filesReady);
    await expectNoHorizontalScroll(page, 'attached');
    await shot(page, 'phone-attached');
    await pressResult(page, 'failed');
    await expectAnnounced(page, /Saved: Failed\./);
    await expect(page.locator('[data-linked-file]')).toHaveCount(1);
    await shot(page, 'phone-recorded-with-file');

    await page.locator('[data-back]').click();
    await expect(page.locator('[data-close-run]')).toBeVisible();
    await openClose(page);
    await expectNoHorizontalScroll(page, 'close dialog');
    await shot(page, 'phone-close-dialog');
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    await expectAnnounced(page, words.closeDone);
    await expectNoHorizontalScroll(page, 'receipt');
    await shot(page, 'phone-closed');
  });
});
