// Another user closes the run while a note is typed or a file is uploading: the page turns
// read-only, the note stays in view and every unsent item is named.
import { expect, test } from '@playwright/test';
import {
  expectAnnounced,
  expectFocus,
  grant,
  installUploads,
  openRun,
  pngFile,
  pressKey,
  RUN,
  variant,
  WORDS,
} from './manual-runs.support';

test('a close while typing a note keeps the note and names what was not sent', async ({ page }) => {
  const words = WORDS.en;
  await openRun(page, 'en', RUN.open, [
    grant('write'),
    variant('recordManualResult', 'closed-by-other'),
  ]);
  await page.keyboard.press('n');
  await expect(page.locator('#manual-run-note')).toBeFocused();
  await page.keyboard.type('note written before the close');
  await page.keyboard.press('Escape');
  await pressKey(page, 'p');

  await expect(page.locator('[data-closed-by-other]')).toBeVisible();
  await expectFocus(page, '[data-closed-by-other]');
  await expectAnnounced(page, words.conflictClosed);
  await expect(page.locator('[data-unsent-case]')).toHaveCount(1);
  await expect(page.locator('[data-unsent-note]')).toContainText('note written before the close');
  await expect(page.locator('[data-unsent-status]')).toContainText('Passed');
  await expect(page.locator('[data-result-buttons]')).toHaveCount(0);
  await expect(page.locator('#manual-run-note')).toHaveCount(0);
  await expect(page.locator('[data-add-files]')).toHaveCount(0);
  await expect(page.locator('[data-close-run]')).toHaveCount(0);
});

test('a close while a file uploads turns the page read-only and names the unsent file', async ({
  page,
}) => {
  const words = WORDS.en;
  await installUploads(page, { delayMs: 500 });
  await openRun(page, 'en', RUN.open, [
    grant('write'),
    variant('completeManualEvidenceUpload', 'closed-by-other'),
  ]);
  await page.locator('[data-file-input]').setInputFiles(pngFile('delayed.png'));
  await expect(page.locator('[data-file]').first()).toHaveAttribute('data-phase', 'uploading');

  await expect(page.locator('[data-closed-by-other]')).toBeVisible();
  await expectFocus(page, '[data-closed-by-other]');
  await expectAnnounced(page, words.conflictClosed);
  await expect(page.locator('[data-unsent-case]')).toHaveCount(1);
  await expect(page.locator('[data-unsent-file]')).toContainText('delayed.png');
  await expect(page.locator('[data-result-buttons]')).toHaveCount(0);
  await expect(page.locator('[data-add-files]')).toHaveCount(0);
});
