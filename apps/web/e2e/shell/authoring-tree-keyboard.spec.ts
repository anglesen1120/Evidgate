import { expect, type Locator, type Page, test } from '@playwright/test';
import { authoringTreePath, IDS, ROOT } from './authoring-tree.helpers';
import { LOCALES } from './support';

/** Keyboard only: walks the page's own tab order, so an unreachable control fails here. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  await expect(target).toBeVisible();
  for (let step = 0; step < 120; step++) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}

/** Tabs inside an open dialog to its footer button; focus must never leave the dialog. */
async function closeByFooter(page: Page, close: string): Promise<void> {
  const dialog = page.getByRole('dialog');
  const button = dialog.getByRole('button', { name: close, exact: true }).last();
  for (let step = 0; step < 12; step++) {
    await page.keyboard.press('Tab');
    expect(await dialog.evaluate((el) => el.contains(document.activeElement))).toBe(true);
    if (await button.evaluate((el) => el === document.activeElement)) break;
  }
  await expect(button).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(dialog).toHaveCount(0);
}

/** Opens from the focused control, then leaves by Escape and by the Close button. */
async function expectDialogReturnsFocus(page: Page, opener: Locator, close: string): Promise<void> {
  await tabTo(page, opener);
  const dialog = page.getByRole('dialog');
  for (const key of ['Enter', 'Space']) {
    await page.keyboard.press(key);
    await expect(dialog.getByRole('heading')).toBeFocused();
    if (key === 'Enter') await page.keyboard.press('Escape');
    else await closeByFooter(page, close);
    await expect(dialog).toHaveCount(0);
    await expect(opener).toBeFocused();
  }
}

for (const locale of LOCALES) {
  const close = locale === 'vi' ? 'Đóng' : 'Close';

  test(`tree and its dialogs work with the keyboard only (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(authoringTreePath(locale));

    const hint = page.locator('button[aria-controls="authoring-tree-keyboard"]');
    await tabTo(page, hint);
    await page.keyboard.press('Enter');
    await expect(hint).toHaveAttribute('aria-expanded', 'true');
    await page.keyboard.press('Escape');
    await expect(hint).toHaveAttribute('aria-expanded', 'false');
    await expect(hint).toBeFocused();

    const disclosure = page.locator(`[data-disclosure="${ROOT}"]`);
    await tabTo(page, disclosure);
    await page.keyboard.press('Enter');
    await expect(disclosure).toHaveAttribute('aria-expanded', 'true');
    const child = page.locator(`[data-disclosure="${IDS[1]}"]`);
    await expect(child).toBeVisible();
    await page.keyboard.press('ArrowDown');
    await expect(child).toBeFocused();
    await page.keyboard.press('Tab');
    const scope = page.locator(`[data-scope="${IDS[1]}"]`);
    await expect(scope).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(scope).toHaveAttribute('aria-current', 'location');
    await expect(page).toHaveURL(new RegExp(`node_id=${IDS[1]}`));

    const rowDetails = page.locator(`[data-node-id="${IDS[1]}"] [data-node-details]`);
    await expectDialogReturnsFocus(page, rowDetails, close);
    const crumbDetails = page.locator('[data-authoring-breadcrumb] [data-node-details]');
    await expectDialogReturnsFocus(page, crumbDetails, close);
  });

  test(`case filters and identifiers work with the keyboard only (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(authoringTreePath(locale));
    await expect(page.locator('app-authoring-case-rows [data-row-id]')).toHaveCount(2);

    const identifiers = page.locator('app-authoring-case-rows [data-case-identifiers]').first();
    await expectDialogReturnsFocus(page, identifiers, close);

    await page.goto(authoringTreePath(locale));
    const priority = page.locator('#authoring-case-priority');
    await tabTo(page, priority);
    await page.keyboard.press('Enter');
    const listbox = page.getByRole('listbox');
    await expect(listbox).toBeVisible();
    // The list sets its highlight after it opens; a key sent before that is lost.
    const options = listbox.getByRole('option');
    await expect(options.first()).toHaveAttribute('data-highlighted', '');
    await page.keyboard.press('ArrowDown');
    await expect(options.nth(1)).toHaveAttribute('data-highlighted', '');
    await page.keyboard.press('Enter');
    await expect(listbox).toHaveCount(0);
    await expect(priority).toBeFocused();
    await tabTo(page, page.locator('[data-case-apply]'));
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(/priority=/);
  });
}
