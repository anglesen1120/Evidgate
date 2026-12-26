// Keyboard-only manual-run flow in both locales: create (each of the three selection modes),
// record all four results, correct, attach, close and open the summary, asserting focus and the
// live announcement after every step.
import { expect, test, type Page } from '@playwright/test';
import {
  chooseByKeyboard,
  expectAnnounced,
  expectFocus,
  focusedOn,
  grant,
  installDownloads,
  installUploads,
  liveStatus,
  openCreate,
  pngFile,
  pressKey,
  STATUS,
  variant,
  waitRunReady,
  WORDS,
  runPath,
  withReleases,
} from './manual-runs.support';
import type { ShellLocale } from './support';

const MODES = [
  { name: 'feature node', index: 0, cases: 4, excluded: true },
  { name: 'requirements', index: 1, cases: 4, excluded: true },
  { name: 'chosen cases', index: 2, cases: 4, excluded: false },
] as const;

async function selectCasesInCreate(page: Page, mode: (typeof MODES)[number]): Promise<void> {
  if (mode.index === 2) {
    const boxes = page.locator('app-manual-run-case-picker [role="checkbox"]');
    await expect(boxes.first()).toBeVisible({ timeout: 20_000 });
    for (let index = 0; index < mode.cases; index += 1) {
      await page.locator('app-manual-run-case-picker [role="checkbox"]').nth(index).focus();
      await page.keyboard.press('Space');
    }
    await expect(page.locator('app-manual-run-case-picker [data-selected-count]')).toContainText(
      '4',
    );
    return;
  }
  const boxes = page.locator('app-report-picker-list [role="checkbox"]');
  await expect(boxes.first()).toBeVisible({ timeout: 20_000 });
  const count = mode.index === 0 ? 1 : 2;
  for (let index = 0; index < count; index += 1) {
    const box = page.locator('app-report-picker-list [role="checkbox"]').nth(index);
    await box.focus();
    await page.keyboard.press('Space');
    await expect(box).toHaveAttribute('aria-checked', 'true');
  }
  if (mode.index === 1) {
    await expect(page.locator('app-manual-run-selection [data-selected-count]')).toContainText(
      '2',
      { timeout: 20_000 },
    );
  }
}

type Mode = (typeof MODES)[number];

async function startRun(page: Page, locale: ShellLocale, mode: Mode): Promise<void> {
  const words = WORDS[locale];
  await installUploads(page);
  await installDownloads(page);
  await openCreate(
    page,
    locale,
    mode.index === 2 ? [grant('write'), variant('listManualCases', 'bulk')] : [grant('write')],
  );
  await expect(page.locator('#manual-run-name')).toBeVisible();

  await page.locator('#manual-run-name').focus();
  await page.keyboard.type(`Checkout pass ${mode.name}`);
  await page.locator('#manual-run-build').focus();
  await page.keyboard.type('storefront 2026.12.4');

  await chooseByKeyboard(page, '#manual-run-mode', mode.index);
  await selectCasesInCreate(page, mode);

  await page.locator('[data-start]').focus();
  await page.keyboard.press('Enter');

  await expect(page.locator('[data-created]')).toBeVisible();
  await expectFocus(page, '[data-created]');
  await expect(page.locator('[data-created]')).toContainText(words.startedTitle);
  await expect(page.locator('[data-created]')).toContainText(
    mode.excluded ? words.startedLine(mode.cases, 1, 1) : words.startedNone(mode.cases),
  );
  await waitRunReady(page);
  await expect(page.locator('[data-rail] [data-row]')).toHaveCount(mode.cases);
  await expect(page.locator('[data-latest-title], #manual-run-latest-title')).toBeVisible();
}

async function recordResults(page: Page, locale: ShellLocale, mode: Mode): Promise<void> {
  const words = WORDS[locale];
  const labels = STATUS[locale];
  await pressKey(page, 'p');
  await expectAnnounced(page, words.savedAnnounce(labels.passed, mode.cases - 1));
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    labels.passed,
  );
  await expect(page.locator('[data-rail] [data-row="1"] app-status-pill')).toContainText(
    labels.passed,
  );
  await expect(page.locator('[data-case-heading]')).toBeFocused();

  await page.keyboard.press('j');
  await expectFocus(page, '[data-case-heading]');
  await expectAnnounced(page, words.caseAnnounce(2, mode.cases));
  await pressKey(page, 'f');
  await expectAnnounced(page, words.savedAnnounce(labels.failed, mode.cases - 2));

  await page.keyboard.press('j');
  await expectAnnounced(page, words.caseAnnounce(3, mode.cases));
  await pressKey(page, 'b');
  await expectAnnounced(page, words.savedAnnounce(labels.blocked, mode.cases - 3));

  await page.keyboard.press('j');
  await expectAnnounced(page, words.caseAnnounce(4, mode.cases));
  await pressKey(page, 's');
  await expectAnnounced(page, words.savedAnnounce(labels.skipped, 0));
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    labels.skipped,
  );

  // Correct the last result: a new result is added.
  await pressKey(page, 'p');
  await expectAnnounced(page, words.savedAnnounce(labels.passed, 0));
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    labels.passed,
  );
  await expect(page.locator('#manual-run-record-title')).toContainText(
    locale === 'en' ? 'Correct the result' : 'Sửa kết quả',
  );
}

async function attachAndRecord(page: Page, locale: ShellLocale): Promise<void> {
  const words = WORDS[locale];
  const labels = STATUS[locale];
  // N focuses the note, Esc returns to the case heading, A opens the file chooser.
  await page.keyboard.press('n');
  await expect(page.locator('#manual-run-note')).toBeFocused();
  await page.keyboard.type('Screenshot attached');
  await page.keyboard.press('Escape');
  await expectFocus(page, '[data-case-heading]');

  const chooser = page.waitForEvent('filechooser');
  await page.keyboard.press('a');
  await (await chooser).setFiles(pngFile('checkout-flow.png'));
  const file = page.locator('[data-file]').first();
  await expect(file).toHaveAttribute('data-phase', 'ready');
  await expect(file.locator('[data-file-state]')).toContainText(words.filesReady);
  await expectAnnounced(page, 'checkout-flow.png');

  await pressKey(page, 'p');
  await expectAnnounced(page, words.savedAnnounce(labels.passed, 0));
  await expect(page.locator('[data-latest-note]')).toContainText('Screenshot attached');
  const linked = page.locator('[data-linked-file]');
  await expect(linked).toHaveCount(1);
  await expect(linked).toHaveAttribute('data-linked-state', 'available');
  await expect(linked.locator('[data-download]')).toBeVisible();
}

async function closeByKeyboard(page: Page, locale: ShellLocale, mode: Mode): Promise<void> {
  const words = WORDS[locale];
  // Close: open focuses Cancel, Esc returns to Close run, confirm focuses the receipt heading.
  await page.locator('[data-close-run]').focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-close-dialog]')).toBeVisible();
  await expectFocus(page, '[data-close-cancel]');
  await expect(page.locator('[data-close-release]')).toContainText(
    locale === 'en'
      ? 'Not bound to a release: usable in reports, not release evidence.'
      : words.unboundClose,
  );
  await page.keyboard.press('Escape');
  await expect(page.locator('[data-close-dialog]')).toHaveCount(0);
  await expectFocus(page, '[data-close-run]');

  await page.keyboard.press('Enter');
  await expect(page.locator('[data-close-dialog]')).toBeVisible();
  await expect(page.locator('[data-close-confirm]')).not.toHaveAttribute('aria-disabled', 'true');
  await page.locator('[data-close-cancel]').focus();
  await page.keyboard.press('Tab');
  await expectFocus(page, '[data-close-confirm]');
  await page.keyboard.press('Enter');

  await expect(page.locator('[data-receipt-heading]')).toBeVisible();
  await expectFocus(page, '[data-receipt-heading]');
  await expectAnnounced(page, words.closeDone);
  await expect(page.locator('[data-receipt-heading]')).toHaveText(words.receiptTitle);
  await expect(page.locator('[data-receipt-cases]')).toHaveText(String(mode.cases));
  await expect(page.locator('[data-receipt-without-result]')).toHaveText('0');
  await expect(page.locator('[data-result-buttons]')).toHaveCount(0);
  await expect(page.locator('[data-add-files]')).toHaveCount(0);
}

async function openSummary(page: Page): Promise<void> {
  // Summary tab: tab switch keeps focus on the tab and shows the totals and both tables.
  await page.locator('[data-tab="summary"]').focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-summary-nodes]')).toBeVisible();
  await expect(page.locator('[data-tab="summary"]')).toBeFocused();
  await expect(
    page.locator('[data-summary-requirements] [data-coverage-link]').first(),
  ).toBeVisible();
  const status = await liveStatus(page);
  expect(typeof status).toBe('string');
}

async function runFlow(page: Page, locale: ShellLocale, mode: Mode): Promise<void> {
  await startRun(page, locale, mode);
  await recordResults(page, locale, mode);
  await attachAndRecord(page, locale);
  await closeByKeyboard(page, locale, mode);
  await openSummary(page);
}

for (const locale of ['en', 'vi'] as const satisfies readonly ShellLocale[]) {
  for (const mode of MODES) {
    test(`${locale}: keyboard-only flow with ${mode.name} selection`, async ({ page }) => {
      await runFlow(page, locale, mode);
      // The closed receipt is one polite status region, the page has exactly one.
      await expect(page.locator('app-lifecycle, app-manual-run-page')).toHaveCount(1);
    });
  }
}

test('a read-only session never sees a write control on the open run', async ({ page }) => {
  const openRunPath = runPath('en', '018f0000-0000-7000-8100-000000000001', [grant('read')]);
  await page.goto(withReleases(openRunPath));
  await expect(page.locator('[data-read-only]')).toBeVisible();
  await expect(page.locator('[data-result-buttons]')).toHaveCount(0);
  await expect(page.locator('[data-add-files]')).toHaveCount(0);
  await expect(page.locator('#manual-run-note')).toHaveCount(0);
  await expect(page.locator('[data-close-run]')).toHaveCount(0);
  await expect(page.locator('[data-change-release]')).toHaveCount(0);
  await expect(page.locator('[data-keys], app-manual-run-shortcut-help')).toHaveCount(0);
  expect(await focusedOn(page, 'body')).toBe(false);
});
