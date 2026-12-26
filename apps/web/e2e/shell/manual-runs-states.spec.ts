// Manual-run states in the browser: a reader's view, every file state and the file limit, the
// download hand-off and a closed run.
import { expect, test, type Page } from '@playwright/test';
import {
  expectAnnounced,
  fixtureLog,
  grant,
  matching,
  newRunPath,
  openList,
  openRun,
  pressKey,
  RUN,
  runPath,
  withReleases,
  STATUS,
  variant,
  WORDS,
  installUploads,
} from './manual-runs.support';
import type { ShellLocale } from './support';
import {
  UPLOAD_URLS,
  LOCALES,
  resultPosts,
  expectNoWriteControl,
  chooseFiles,
  fileRow,
  allowDownloads,
} from './manual-runs-states.support';

test.describe('a reader without manual_run:write', () => {
  for (const locale of LOCALES) {
    test(`${locale}: list, detail and summary are readable and hold no write control`, async ({
      page,
    }) => {
      const words = WORDS[locale];
      await openList(page, locale, [grant('read')]);
      await expect(page.locator('[data-run-link]').first()).toBeVisible();
      await expect(page.locator('[data-new-run]')).toHaveCount(0);
      if (locale === 'en') await expect(page.getByText(words.readOnly)).toBeVisible();

      await page.goto(withReleases(runPath(locale, RUN.open, [grant('read')], 1)));
      await expect(page.locator('[data-read-only]')).toContainText(words.readOnly);
      await expect(page.locator('[data-case-heading]')).toContainText(
        'Sign in with the invited account',
      );
      await expect(page.locator('app-manual-run-latest-result').first()).toContainText(
        STATUS[locale].passed,
      );
      await expectNoWriteControl(page);

      await page.locator('[data-tab="summary"]').click();
      await expect(page.locator('[data-summary-nodes]')).toBeVisible();
      await expectNoWriteControl(page);

      // The single keys are inert for a reader.
      await page.locator('[data-tab="cases"]').click();
      await pressKey(page, 'p');
      await pressKey(page, 'n');
      expect(await resultPosts(page)).toBe(0);
    });

    test(`${locale}: /new refuses in words and shows no form`, async ({ page }) => {
      await page.goto(newRunPath(locale, [grant('read')]));
      await expect(page.locator('[data-refused]')).toContainText(WORDS[locale].createRefused);
      await expect(page.locator('#manual-run-name')).toHaveCount(0);
      await expect(page.locator('[data-start]')).toHaveCount(0);
      await expect(page.locator('app-manual-run-selection')).toHaveCount(0);
    });
  }
});

test.describe('file states', () => {
  test('a result shows ready, scan pending, refused, failed with retry, expired and uploading', async ({
    page,
  }) => {
    const words = WORDS.en;
    await installUploads(page, { delayMs: 2500 });
    await openRun(page, 'en', RUN.bound);
    await chooseFiles(page, [
      'ok.png',
      'scan-pending.png',
      'too-large.png',
      'rejected.png',
      'upload-failed.png',
      'expired.png',
      'slow.png',
    ]);
    await expect(fileRow(page, 'slow.png')).toHaveAttribute('data-phase', 'uploading');
    await expect(fileRow(page, 'slow.png').locator('progress')).toBeVisible();
    await expect(fileRow(page, 'slow.png').locator('[data-file-state]')).toContainText(
      words.filesUploading,
    );

    await expect(fileRow(page, 'ok.png')).toHaveAttribute('data-phase', 'ready');
    await expect(fileRow(page, 'ok.png').locator('[data-file-state]')).toContainText(
      words.filesReady,
    );
    await expect(fileRow(page, 'scan-pending.png')).toHaveAttribute('data-phase', 'ready');
    await expect(fileRow(page, 'scan-pending.png').locator('[data-file-state]')).toContainText(
      words.filesScanPending,
    );
    for (const name of ['too-large.png', 'rejected.png']) {
      await expect(fileRow(page, name)).toHaveAttribute('data-phase', 'refused');
      await expect(fileRow(page, name).locator('[data-file-state]')).toContainText(
        words.filesRefused,
      );
      await expect(fileRow(page, name).locator('[data-file-retry]')).toHaveCount(0);
    }
    await expect(fileRow(page, 'upload-failed.png')).toHaveAttribute('data-phase', 'failed');
    await expect(fileRow(page, 'upload-failed.png').locator('[data-file-state]')).toContainText(
      words.filesFailed,
    );
    await expect(fileRow(page, 'upload-failed.png').locator('[data-file-retry]')).toBeVisible();
    await expect(fileRow(page, 'expired.png')).toHaveAttribute('data-phase', 'expired');
    await expect(fileRow(page, 'expired.png').locator('[data-file-state]')).toContainText(
      words.filesExpired,
    );
    await expect(fileRow(page, 'expired.png').locator('[data-file-retry]')).toBeVisible();

    await expect(fileRow(page, 'slow.png')).toHaveAttribute('data-phase', 'ready', {
      timeout: 10_000,
    });
  });

  test('a flaky upload recovers through its retry button', async ({ page }) => {
    await installUploads(page);
    await openRun(page, 'en', RUN.bound);
    await chooseFiles(page, ['flaky.png']);
    const row = fileRow(page, 'flaky.png');
    await expect(row).toHaveAttribute('data-phase', 'failed');
    await row.locator('[data-file-retry]').click();
    await expect(row).toHaveAttribute('data-phase', 'ready');
  });

  test('the selecting and scanning phases are shown while the server is slow', async ({ page }) => {
    const words = WORDS.en;
    await installUploads(page);
    await openRun(page, 'en', RUN.bound, [
      grant('write'),
      variant('createManualEvidenceUploadUrl', 'slow'),
      variant('completeManualEvidenceUpload', 'slow'),
    ]);
    await chooseFiles(page, ['pending-state.png']);
    const row = fileRow(page, 'pending-state.png');
    await expect(row).toHaveAttribute('data-phase', 'selecting');
    await expect(row).toHaveAttribute('data-phase', 'scanning', { timeout: 10_000 });
    await expect(row.locator('[data-file-state]')).toContainText(words.filesChecking);
    await expect(row).toHaveAttribute('data-phase', 'ready', { timeout: 10_000 });
  });

  test('an 11th file is refused before any upload request', async ({ page }) => {
    const words = WORDS.en;
    const uploads = await installUploads(page);
    await openRun(page, 'en', RUN.bound);
    const first = Array.from({ length: 10 }, (_, index) => `file-${index + 1}.png`);
    await chooseFiles(page, first);
    await expect(page.locator('[data-file][data-phase="ready"]')).toHaveCount(10);
    await expect(page.locator('[data-file-limit]')).toHaveCount(0);
    const requestsBefore = matching(await fixtureLog(page), 'POST', UPLOAD_URLS).length;
    expect(requestsBefore).toBe(10);

    await chooseFiles(page, ['file-11.png']);
    await expect(page.locator('[data-file-limit]')).toContainText(words.filesLimit);
    await expect(page.locator('[data-file]')).toHaveCount(10);
    await expect(fileRow(page, 'file-11.png')).toHaveCount(0);
    await page.waitForTimeout(400);
    expect(matching(await fixtureLog(page), 'POST', UPLOAD_URLS)).toHaveLength(requestsBefore);
    expect(uploads.puts).toHaveLength(10);
  });

  test('a file that failed the scan or is not usable offers no download', async ({ page }) => {
    await openRun(page, 'en', RUN.linked);
    const states = page.locator('[data-linked-file]');
    await expect(states).toHaveCount(3);
    await expect(page.locator('[data-linked-state="available"] [data-download]')).toHaveCount(1);
    for (const state of ['blocked', 'scanning']) {
      const row = page.locator(`[data-linked-state="${state}"]`);
      await expect(row).toHaveCount(1);
      await expect(row.locator('[data-download]')).toHaveCount(0);
    }
    await expect(page.locator('[data-linked-state="blocked"]')).toContainText(
      WORDS.en.filesFlagged,
    );

    await page.locator('[data-next]').click();
    await expect(page.locator('[data-linked-file]')).toHaveCount(3);
    await expect(
      page.locator(
        '[data-linked-state="refused"], [data-linked-state="expired"], [data-linked-state="unfinished"]',
      ),
    ).toHaveCount(3);
    await expect(page.locator('[data-linked-file] [data-download]')).toHaveCount(0);
  });

  test('pressing download opens a new tab and leaves the app address alone', async ({
    page,
    context,
  }) => {
    await page.addInitScript(() => {
      const clicks: { href: string; target: string; rel: string }[] = [];
      Reflect.set(window, '__anchorClicks', clicks);
      // eslint-disable-next-line @typescript-eslint/unbound-method -- called with the anchor as receiver
      const original = HTMLAnchorElement.prototype.click;
      HTMLAnchorElement.prototype.click = function click(this: HTMLAnchorElement): void {
        clicks.push({ href: this.href, target: this.target, rel: this.rel });
        original.call(this);
      };
    });
    await allowDownloads(context);
    await openRun(page, 'en', RUN.linked);
    const before = page.url();
    const popupPromise = context.waitForEvent('page');
    await page.locator('[data-linked-state="available"] [data-download]').click();
    const popup = await popupPromise;
    await popup.waitForURL(/^https:\/\/fixture-download\.invalid\/files\//, { timeout: 8000 });
    expect(popup.url()).toMatch(/^https:\/\/fixture-download\.invalid\/files\//);
    expect(await popup.evaluate(() => window.opener === null)).toBe(true);
    expect(page.url()).toBe(before);
    await expect(page.locator('[data-download-started]')).toContainText(/download was started/i);
    const clicks = await page.evaluate((): unknown => Reflect.get(window, '__anchorClicks'));
    expect(clicks).toEqual([
      expect.objectContaining({ target: '_blank', rel: 'noopener noreferrer' }),
    ]);
  });
});

test.describe('a closed run', () => {
  async function expectClosedAndReadOnly(page: Page, locale: ShellLocale): Promise<void> {
    await expect(page.locator('[data-receipt-heading]')).toHaveText(WORDS[locale].receiptTitle);
    await expectNoWriteControl(page);
    await expect(page.locator('[data-close-dialog]')).toHaveCount(0);
    const text = await page.locator('#main-content').innerText();
    expect(text).not.toMatch(/\b(PASS|FAIL)(ED)?\b/);
    expect(text).not.toMatch(
      /\b(release|run|build|overall)\b\W+(has\s+|is\s+)?(passed|failed|approved|accepted)\b/i,
    );
    const before = await resultPosts(page);
    await pressKey(page, 'p');
    await pressKey(page, 'j');
    await page.waitForTimeout(300);
    expect(await resultPosts(page)).toBe(before);
  }

  for (const locale of LOCALES) {
    test(`${locale}: an unbound closed run disables every write and survives a reload`, async ({
      page,
    }) => {
      await page.goto(withReleases(runPath(locale, RUN.closed, [grant('write')])));
      await expectClosedAndReadOnly(page, locale);
      await page.reload();
      await expect(page.locator('[data-case-heading]')).toBeVisible();
      await expectClosedAndReadOnly(page, locale);
      expect(await resultPosts(page)).toBe(0);
    });
  }

  test('a bound closed run is read-only, says the decision is separate and survives a reload', async ({
    page,
  }) => {
    const words = WORDS.en;
    await page.goto(withReleases(runPath('en', RUN.closedBound, [grant('write')])));
    await expect(page.locator('[data-receipt-separate]')).toContainText(words.boundSeparate);
    await expectClosedAndReadOnly(page, 'en');
    await page.reload();
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await expect(page.locator('[data-receipt-separate]')).toContainText(words.boundSeparate);
    await expectClosedAndReadOnly(page, 'en');
    expect(await resultPosts(page)).toBe(0);
  });

  test('closing a bound run through the dialog shows the receipt and disables writes', async ({
    page,
  }) => {
    const words = WORDS.en;
    await openRun(page, 'en', RUN.bound);
    await pressKey(page, 'p');
    await expectAnnounced(page, words.savedAnnounce(STATUS.en.passed, 4));
    await page.locator('[data-close-run]').click();
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    await expect(page.locator('[data-receipt-separate]')).toContainText(words.boundSeparate);
    await expectClosedAndReadOnly(page, 'en');
  });
});
