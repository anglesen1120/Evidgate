// Manual-run states in the browser: a reader's view, every file state and the file limit, the
// download hand-off, a closed run, the single-key shortcut gates, 500 cases and hostile text.
import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import {
  expectAnnounced,
  fixtureLog,
  grant,
  liveStatus,
  manualPath,
  matching,
  newRunPath,
  openList,
  openRun,
  pngFile,
  pressKey,
  RUN,
  STATUS,
  variant,
  WORDS,
  installUploads,
} from './manual-runs.support';
import type { ShellLocale } from './support';

const RESULTS = /\/manual-runs\/[^/]+\/results$/;
const UPLOAD_URLS = /\/files\/upload-url$/;
const LOCALES = ['en', 'vi'] as const satisfies readonly ShellLocale[];
const WRITE_CONTROLS = [
  '[data-result-buttons]',
  '[data-add-files]',
  '[data-file-input]',
  '#manual-run-note',
  '[data-close-run]',
  '[data-change-release]',
  '[data-keys]',
  'app-manual-run-shortcut-help',
];

async function resultPosts(page: Page): Promise<number> {
  return matching(await fixtureLog(page), 'POST', RESULTS).length;
}

async function expectNoWriteControl(page: Page): Promise<void> {
  for (const selector of WRITE_CONTROLS) {
    await expect(page.locator(selector), `${selector} must not be in the DOM`).toHaveCount(0);
  }
}

async function chooseFiles(page: Page, names: readonly string[]): Promise<void> {
  await page.locator('[data-file-input]').setInputFiles(names.map((name) => pngFile(name)));
}

function fileRow(page: Page, name: string) {
  return page
    .locator('[data-file]')
    .filter({ has: page.locator('[data-file-name]', { hasText: name }) });
}

async function allowDownloads(context: BrowserContext): Promise<void> {
  await context.route('https://fixture-download.invalid/**', (route) =>
    route.fulfill({
      status: 200,
      headers: { 'Content-Type': 'text/html' },
      body: '<p>fixture download</p>',
    }),
  );
}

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

      await openRun(page, locale, RUN.open, [grant('read')], 1);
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
      await openRun(page, locale, RUN.closed);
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
    await openRun(page, 'en', RUN.closedBound);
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

test.describe('single-key shortcuts', () => {
  test('do nothing inside a text field and keep what was typed', async ({ page }) => {
    await openRun(page, 'en', RUN.bound);
    await page.locator('#manual-run-note').focus();
    await page.keyboard.type('pfbsjkuna');
    await expect(page.locator('#manual-run-note')).toHaveValue('pfbsjkuna');
    expect(await resultPosts(page)).toBe(0);
    await expect(page.locator('[data-case-position]')).toContainText('1');
    expect(page.url()).not.toMatch(/case=2/);
  });

  test('do nothing inside an open dialog', async ({ page }) => {
    await openRun(page, 'en', RUN.bound);
    await page.locator('[data-close-run]').click();
    await expect(page.locator('[data-close-dialog]')).toBeVisible();
    await page.keyboard.press('p');
    await page.keyboard.press('j');
    await page.keyboard.press('n');
    await page.waitForTimeout(300);
    await expect(page.locator('[data-close-dialog]')).toBeVisible();
    expect(await resultPosts(page)).toBe(0);
    expect(page.url()).not.toMatch(/case=2/);
    await page.keyboard.press('Escape');
    await expect(page.locator('[data-close-dialog]')).toHaveCount(0);
    // Positive control: the same key acts once the dialog is gone.
    await pressKey(page, 'p');
    await expectAnnounced(page, WORDS.en.savedAnnounce(STATUS.en.passed, 4));
    expect(await resultPosts(page)).toBe(1);
  });

  test('do nothing with a modifier held', async ({ page }) => {
    await openRun(page, 'en', RUN.bound);
    await page.locator('[data-case-heading]').focus();
    for (const combo of ['Control+p', 'Meta+p', 'Alt+p', 'Shift+P', 'Control+j', 'Alt+j']) {
      await page.keyboard.press(combo);
    }
    await page.waitForTimeout(300);
    expect(await resultPosts(page)).toBe(0);
    expect(page.url()).not.toMatch(/case=2/);
    await pressKey(page, 'p');
    await expectAnnounced(page, WORDS.en.savedAnnounce(STATUS.en.passed, 4));
    expect(await resultPosts(page)).toBe(1);
  });

  test('can be turned off, stay off after a reload and be turned on again', async ({ page }) => {
    const words = WORDS.en;
    await openRun(page, 'en', RUN.bound);
    await page.locator('app-manual-run-shortcut-help summary').click();
    const toggle = page.getByRole('checkbox', { name: words.shortcutToggle });
    await expect(toggle).toBeChecked();
    await toggle.click();
    await expect(toggle).not.toBeChecked();
    await expect(page.locator('app-manual-run-shortcut-help kbd')).toHaveCount(0);
    await expect(page.locator('[data-result="passed"]')).not.toHaveAttribute(
      'aria-keyshortcuts',
      /.+/,
    );
    await pressKey(page, 'p');
    await pressKey(page, 'j');
    await page.waitForTimeout(300);
    expect(await resultPosts(page)).toBe(0);
    expect(page.url()).not.toMatch(/case=2/);
    // Buttons still work with the keys off.
    await page.locator('[data-result="passed"]').click();
    await expectAnnounced(page, words.savedAnnounce(STATUS.en.passed, 4));

    await page.reload();
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await page.locator('app-manual-run-shortcut-help summary').click();
    await expect(page.getByRole('checkbox', { name: words.shortcutToggle })).not.toBeChecked();
    await page.getByRole('checkbox', { name: words.shortcutToggle }).click();
    await pressKey(page, 'f');
    await expectAnnounced(page, words.savedAnnounce(STATUS.en.failed, 4));
  });
});

test.describe('500 cases', () => {
  test('first render, next case and record show no stall and cost no request per case', async ({
    page,
  }) => {
    await page.addInitScript(() => {
      const tasks: number[] = [];
      Reflect.set(window, '__longTasks', tasks);
      new PerformanceObserver((list) => {
        for (const entry of list.getEntries()) tasks.push(entry.duration);
      }).observe({ type: 'longtask', buffered: true });
    });
    const heading = page.locator('[data-case-heading]');
    const started = performance.now();
    await page.goto(manualPath('en', `/${RUN.big}`, [grant('write')]));
    await expect(heading).toContainText('Case number 1 of the large regression');
    await expect(page.locator('[data-rail] [data-row]').first()).toBeVisible();
    const firstRender = performance.now() - started;

    const rows = await page.locator('[data-rail] [data-row]').count();
    expect(rows, 'the case list is paged, not 500 rows').toBeLessThan(500);

    const nextStart = performance.now();
    await pressKey(page, 'j');
    await expect(heading).toContainText('Case number 2 of the large regression');
    const nextCase = performance.now() - nextStart;
    const afterFirstMove = (await fixtureLog(page)).length;

    for (let step = 3; step <= 22; step += 1) {
      await page.keyboard.press('j');
      await expect(heading).toContainText(`Case number ${step} of`);
    }
    const afterManyMoves = await fixtureLog(page);
    const caseReads = afterManyMoves.filter(
      (call) => call.method === 'GET' && /\/cases\//.test(call.url),
    );
    expect(caseReads, 'no read per case').toHaveLength(0);
    expect(afterManyMoves.length - afterFirstMove, '20 moves cost no request').toBe(0);

    const recordStart = performance.now();
    await pressKey(page, 'p');
    await expectAnnounced(page, WORDS.en.savedAnnounce(STATUS.en.passed, 499));
    const record = performance.now() - recordStart;
    const log = await fixtureLog(page);
    expect(matching(log, 'POST', RESULTS)).toHaveLength(1);
    expect(
      log.filter((call) => call.method === 'GET' && /\/manual-runs\/[^/]+(\?|$)/.test(call.url))
        .length,
    ).toBeLessThanOrEqual(4);

    const longTasks = await page.evaluate((): unknown => Reflect.get(window, '__longTasks'));
    const longest = Array.isArray(longTasks)
      ? Math.max(0, ...longTasks.filter((v): v is number => typeof v === 'number'))
      : 0;
    console.log(
      `[manual-runs-states] 500 cases: first render ${firstRender.toFixed(0)} ms (goto to case 1 visible, includes app start), ` +
        `next case ${nextCase.toFixed(0)} ms, record ${record.toFixed(0)} ms, longest long task ${longest.toFixed(0)} ms, ` +
        `rail rows ${rows}, requests ${log.length}, status "${await liveStatus(page)}"`,
    );
    expect(firstRender).toBeLessThan(8000);
    expect(nextCase).toBeLessThan(1000);
    expect(record).toBeLessThan(1500);
    expect(longest).toBeLessThan(600);
  });
});

test.describe('markup and bidi controls in user text', () => {
  test('are shown as text, isolated, and never run', async ({ page }) => {
    const dialogs: string[] = [];
    page.on('dialog', (dialog) => {
      dialogs.push(dialog.message());
      void dialog.dismiss();
    });
    await installUploads(page);
    await openRun(page, 'en', RUN.markup, [grant('write')], 1);
    const main = page.locator('#main-content');

    // Run name and build label: format characters are made visible, markup stays text.
    await expect(page.locator('[data-run-facts]')).toContainText(
      '<svg onload=alert(4)> ⟨U+200F⟩build-12',
    );
    await expect(page.getByRole('heading', { level: 1 })).toContainText(
      '<b>Release</b> ⟨U+200F⟩⟨U+200E⟩storefront ⟨U+200C⟩12',
    );

    // Case text: title, precondition, step.
    const heading = page.locator('[data-case-heading]');
    await expect(heading).toContainText(`<img src=x onerror="alert('x')"> script check`);
    await expect(heading.locator('bdi[dir="auto"]')).toHaveCount(1);
    await expect(page.locator('[data-case-column]')).toContainText('<b>not bold</b>');
    await expect(page.locator('[data-case-column]')).toContainText(
      '<script>alert(1)</script> type',
    );
    await expect(page.locator('[data-case-column]')).toContainText('<i>seen as text</i>');

    // Note and file name of the latest result.
    await expect(page.locator('[data-latest-note]')).toContainText(
      '<b>note</b> <script>alert(2)</script>',
    );
    await expect(page.locator('[data-latest-note] bdi[dir="auto"]')).toHaveCount(1);
    await expect(page.locator('[data-linked-file]')).toContainText(
      '<img src=y onerror=alert(3)>.png',
    );

    // None of it became an element.
    for (const injected of ['img', 'script', 'svg', 'main b', 'main i']) {
      const selector = injected.startsWith('main')
        ? `#main-content ${injected.slice(5)}`
        : `#main-content ${injected}`;
      const count = await page.locator(selector).count();
      const allowed =
        injected === 'svg'
          ? await main
              .locator('svg')
              .evaluateAll((nodes) => nodes.filter((node) => node.hasAttribute('onload')).length)
          : count;
      expect(allowed, `${injected} injected from user text`).toBe(0);
    }
    const spoofed = await main
      .locator('bdi')
      .evaluateAll(
        (nodes) => nodes.filter((node) => getComputedStyle(node).unicodeBidi !== 'isolate').length,
      );
    expect(spoofed, 'every bdi is isolated').toBe(0);

    // A note typed now, and a file named with markup and a right-to-left override.
    await page.locator('[data-rail] [data-row="2"]').click();
    await expect(heading).toContainText('Tiếng Việt');
    await page.locator('#manual-run-note').fill('<u>mine</u> \u202eevil');
    await chooseFiles(page, ['<img src=z onerror=alert(5)>\u202e.png']);
    const tray = page.locator('[data-file-name]');
    await expect(tray).toContainText('<img src=z onerror=alert(5)>⟨U+202E⟩.png');
    await expect(page.locator('[data-file][data-phase="ready"]')).toHaveCount(1);
    await expect(page.locator('[data-file] [data-file-name]')).toHaveCount(1);
    await page.locator('[data-result="failed"]').click();
    await expect(page.locator('[data-latest-note]')).toContainText('<u>mine</u>');
    await expect(page.locator('[data-latest-note]')).toContainText('evil');
    await expect(page.locator('[data-linked-file]')).toContainText(
      '<img src=z onerror=alert(5)>⟨U+202E⟩.png',
    );
    expect(await page.locator('#main-content u, #main-content img').count()).toBe(0);

    // The list shows the run name as text too.
    await page.goto(manualPath('en', '', [grant('write')]));
    const link = page.locator('[data-run-link]', { hasText: '<b>Release</b>' });
    await expect(link).toContainText('⟨U+200F⟩⟨U+200E⟩storefront');
    await expect(link.locator('bdi')).toHaveCount(1);
    await expect(page.locator('[data-run-link] b')).toHaveCount(0);
    expect(dialogs, 'no script of user text ran').toEqual([]);
  });
});
