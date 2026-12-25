import { expect, test, type Page } from '@playwright/test';

import {
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  localePath,
  waitForDialogAnimations,
  withVariants,
  type ShellLocale,
} from './support';

const CASE = 'a4430000-0000-4000-8000-000000000001';
const FIRST_VERSION = 'a4430000-0000-4000-8000-000000000101';

async function openEditor(page: Page, locale: ShellLocale) {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(
    withVariants(
      localePath(
        locale,
        `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring/cases/${CASE}`,
      ),
      ['?fixture.variant.listPermissions=authoring-editor-write'],
    ),
  );
  await expect(page.locator('#case-title')).toBeVisible();
}

/** A name a failure can be read from: the id, else the control's own data attribute. */
const focused = (page: Page) =>
  page.evaluate(() => {
    const element = document.activeElement;
    if (!element) return 'nothing';
    if (element.id) return element.id;
    const marker = element
      .getAttributeNames()
      .find((name) => /^data-(step-(up|down|remove|add)|editor-save)$/.test(name));
    if (marker) return `${marker}${element.getAttribute(marker) || ''}`;
    return element.tagName.toLowerCase();
  });

for (const locale of LOCALES) {
  test.describe('Editor keyboard and focus return ' + locale, () => {
    test('closing the restore dialog returns focus to the Restore button', async ({ page }) => {
      await openEditor(page, locale);
      await page.locator('[data-editor-timeline-tab]').click();
      await page.locator(`[data-inspect-version="${FIRST_VERSION}"]`).click();
      const opener = page.locator('[data-restore-open]');
      const dialog = page.getByRole('dialog');

      for (const leave of ['escape', 'cancel'] as const) {
        await opener.focus();
        await page.keyboard.press('Enter');
        await waitForDialogAnimations(page, '[role="dialog"]');
        await expect(page.locator('[data-restore-cancel]')).toBeFocused();
        await page.keyboard.press(leave === 'escape' ? 'Escape' : 'Enter');
        await expect(dialog).toHaveCount(0);
        await expect(opener, leave).toBeFocused();
      }
    });

    test('closing the link and unlink bug dialogs returns focus to their openers', async ({
      page,
    }) => {
      await openEditor(page, locale);
      const link = page.locator('[data-open-bugs-link]');
      await link.focus();
      await page.keyboard.press('Enter');
      const picker = page.locator('[data-bug-picker]');
      await expect(picker.locator('input[type="search"]')).toBeFocused();
      await page.keyboard.press('Escape');
      await expect(picker).toHaveCount(0);
      await expect(link).toBeFocused();

      const unlink = page.locator('[data-unlink]').first();
      await unlink.focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-bug-keep]')).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-bug-unlink-dialog]')).toHaveCount(0);
      await expect(unlink).toBeFocused();
    });

    test('Tab walks the whole edit form in reading order up to Save', async ({ page }) => {
      await openEditor(page, locale);
      const step = (index: number) =>
        ['action', 'expected', 'data'].map((field) => `case-step-${index}-${field}`);
      // A move that cannot happen is natively disabled, so Tab passes it.
      const expected = [
        'case-title',
        'case-description',
        'case-precondition',
        'case-priority',
        ...step(0),
        'data-step-down0',
        'data-step-remove0',
        ...step(1),
        'data-step-up1',
        'data-step-remove1',
        'data-step-add',
        'case-reason',
        'data-editor-save',
      ];
      await page.locator('#case-title').focus();
      const visited = [await focused(page)];
      while (visited.length < expected.length) {
        await page.keyboard.press('Tab');
        visited.push(await focused(page));
      }
      expect(visited).toEqual(expected);
    });
  });
}
