// Filing and write-consent screens at desktop and phone widths, in both themes and languages: no
// sideways scroll, no accessibility finding, and the desktop-only actions held back when narrow.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { LOCALES, seedStoredTheme, THEMES, waitForDialogAnimations } from './support';
import {
  dialog,
  entry,
  filingCalls,
  keysOf,
  openFailedResult,
  openPreview,
  primary,
} from './tracker-filing.support';
import {
  card,
  expectNoHorizontalPageScroll,
  TRACKER_WRITER,
  trackersPath,
  variant,
} from './tracker.support';

const WIDE = { width: 1440, height: 900 };
const NARROW = { width: 390, height: 844 };

async function check(page: Page, name: string): Promise<void> {
  await expectNoHorizontalPageScroll(page, name);
  // Before the scan, which scrolls the page while it measures.
  await page.screenshot({ path: test.info().outputPath(`${name}.png`) });
  await expectNoA11yViolations(page, name);
}

/** A dialog scrolls down only: nothing inside it may push it sideways or out of the viewport. */
async function expectDialogFits(page: Page, selector: string): Promise<void> {
  await waitForDialogAnimations(page, selector);
  const box = await page.locator(selector).evaluate((node) => {
    const surface = node.closest('[role="dialog"], [role="alertdialog"]') ?? node;
    const rect = surface.getBoundingClientRect();
    return {
      sideways: surface.scrollWidth - surface.clientWidth,
      left: rect.left,
      right: window.innerWidth - rect.right,
      top: rect.top,
      bottom: window.innerHeight - rect.bottom,
    };
  });
  expect(box.sideways, 'dialog scrolls sideways').toBeLessThanOrEqual(0);
  for (const side of ['left', 'right', 'top', 'bottom'] as const) {
    expect(box[side], `dialog leaves the viewport at ${side}`).toBeGreaterThanOrEqual(0);
  }
}

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    const tag = `${theme}-${locale}`;

    test(`manual result entry is a button when wide and a sentence when narrow (${tag})`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);
      await page.setViewportSize(WIDE);
      await openFailedResult(page, { locale });
      await entry(page).scrollIntoViewIfNeeded();
      await check(page, `entry-1440-${tag}`);

      await page.setViewportSize(NARROW);
      await expect(entry(page)).toHaveCount(0);
      const wider = page.locator('[data-filing-wider]');
      // The result keys stick to the bottom of this page: centre the sentence above them.
      await wider.evaluate((node) => node.scrollIntoView({ block: 'center' }));
      await expect(wider).toBeInViewport();
      await check(page, `entry-390-${tag}`);
    });

    test(`the preview holds its send when narrowed and keeps the key (${tag})`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);
      await page.setViewportSize(WIDE);
      await openPreview(page, { locale, create: 'lost' });
      await expectDialogFits(page, '[data-filing-dialog]');
      await check(page, `preview-1440-${tag}`);

      await primary(page).click();
      await expect(dialog(page).locator('[data-filing-message]')).toBeFocused();

      await page.setViewportSize(NARROW);
      await expect(dialog(page).locator('[data-filing-narrow]')).toBeVisible();
      await expect(primary(page)).toHaveAttribute('aria-disabled', 'true');
      await primary(page).focus();
      await page.keyboard.press('Enter');
      expect((await filingCalls(page)).creates).toHaveLength(1);
      await expectDialogFits(page, '[data-filing-dialog]');
      await check(page, `narrowed-390-${tag}`);

      await page.setViewportSize(WIDE);
      await expect(primary(page)).toHaveAttribute('aria-disabled', 'false');
      await primary(page).click();
      await expect(dialog(page).locator('[data-filing-message]')).toContainText('PAY-601');
      const keys = keysOf((await filingCalls(page)).creates);
      expect(keys).toHaveLength(2);
      expect(keys[1]).toBe(keys[0]);
      await expectDialogFits(page, '[data-filing-dialog]');
      await check(page, `success-1440-${tag}`);

      await page.setViewportSize(NARROW);
      await expectDialogFits(page, '[data-filing-dialog]');
      await check(page, `success-390-${tag}`);
    });

    for (const [state, connections] of [
      ['on', 'jira-may-file'],
      ['off', 'jira-active'],
    ] as const) {
      test(`the card with filing ${state} offers its control only when wide (${tag})`, async ({
        page,
      }) => {
        await seedStoredTheme(page, theme);
        await page.setViewportSize(WIDE);
        await page.goto(
          trackersPath(locale, [TRACKER_WRITER, variant('listTrackerConnections', connections)]),
        );
        const jira = card(page, 'jira_cloud');
        const control = jira.locator('[data-tracker-allow], [data-tracker-withdraw]');
        await expect(control).toHaveCount(1);
        await jira.locator('[data-tracker-write-state]').scrollIntoViewIfNeeded();
        await check(page, `card-${state}-1440-${tag}`);

        await page.setViewportSize(NARROW);
        await expect(control).toHaveCount(0);
        await expect(jira.locator('[data-tracker-disclosure]')).toBeVisible();
        await jira.locator('[data-tracker-write-state]').scrollIntoViewIfNeeded();
        await check(page, `card-${state}-390-${tag}`);
      });
    }

    test(`the withdraw question fits and holds its confirm when narrow (${tag})`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);
      await page.setViewportSize(WIDE);
      await page.goto(
        trackersPath(locale, [TRACKER_WRITER, variant('listTrackerConnections', 'jira-may-file')]),
      );
      await card(page, 'jira_cloud').locator('[data-tracker-withdraw]').click();
      await expectDialogFits(page, '[data-tracker-dialog]');
      await check(page, `withdraw-1440-${tag}`);

      await page.setViewportSize(NARROW);
      const confirm = page.locator('[data-tracker-confirm]');
      await expect(page.locator('#tracker-withdraw-narrow')).toBeVisible();
      await expect(confirm).toHaveAttribute('aria-disabled', 'true');
      await expectDialogFits(page, '[data-tracker-dialog]');
      await check(page, `withdraw-390-${tag}`);
    });
  }
}
