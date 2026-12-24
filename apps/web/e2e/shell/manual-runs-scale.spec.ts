// Manual-run single-key shortcuts, 500 cases and hostile text in the browser.
import { expect, test } from '@playwright/test';
import {
  expectAnnounced,
  fixtureLog,
  grant,
  liveStatus,
  manualPath,
  matching,
  openRun,
  pressKey,
  RUN,
  STATUS,
  WORDS,
  installUploads,
} from './manual-runs.support';
import type {} from './support';
import { RESULTS, resultPosts, chooseFiles } from './manual-runs-states.support';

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
