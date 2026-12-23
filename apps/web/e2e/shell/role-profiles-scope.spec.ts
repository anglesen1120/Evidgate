// An unsaved profile draft against the ways out of its project: the real scope switcher and the
// browser's own Back, where the scope guards move the session before the leave question is asked.
import { expect, test, type Page } from '@playwright/test';
import { open, PAYMENTS, PROFILES, sent, WRITER } from './role-profiles.support';
import { chooseScope, expectScopeValue, scopeControl } from './scope-controls';
import { PROJECT_CHECKOUT, PROJECT_STOREFRONT } from './support';

const INSTRUCTIONS = '#role-instructions';
const SAVES = /\/role-profiles\/[^/]+$/;
const CREATES = /\/role-profiles$/;
const AI_SETTINGS_OF_CHECKOUT = new RegExp(`/projects/${PROJECT_CHECKOUT}/ai-settings(\\?|$)`);

const stay = (page: Page) => page.locator('[data-leave-cancel]');
const discard = (page: Page) => page.locator('[data-leave-discard]');

async function switchProject(page: Page): Promise<void> {
  await chooseScope(page, scopeControl(page, 1), PROJECT_CHECKOUT);
  await expect(page.getByRole('alertdialog')).toBeVisible();
}

test('switching project on a dirty profile asks first and keeps the draft', async ({ page }) => {
  await open(page, `${PROFILES}/${PAYMENTS}`, [WRITER]);
  await page.locator(INSTRUCTIONS).fill('Draft for one project only.');

  await switchProject(page);
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('Draft for one project only.');
  await stay(page).click();
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(page).toHaveURL(new RegExp(`${PROFILES}/${PAYMENTS}`));
  await expectScopeValue(scopeControl(page, 1), PROJECT_STOREFRONT);
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('Draft for one project only.');
  // Staying has to leave the editor usable, in the project it was opened in.
  await page.locator('[data-role-save]').click();
  await expect(page.locator('[data-role-status]')).toContainText('Saved as version 3');
  expect(await sent(page, 'PUT', SAVES)).toHaveLength(1);

  await page.locator(INSTRUCTIONS).fill('A second draft.');
  await switchProject(page);
  await discard(page).click();
  await expect(page).toHaveURL(AI_SETTINGS_OF_CHECKOUT);
  expect(await sent(page, 'PUT', SAVES)).toHaveLength(1);
});

test('switching project on a new profile keeps the typed name until discarded', async ({
  page,
}) => {
  await open(page, `${PROFILES}/new`, [WRITER]);
  await page.locator('#role-name').fill('Unsaved new profile');

  await switchProject(page);
  await stay(page).click();
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(page.locator('#role-name')).toHaveValue('Unsaved new profile');

  await switchProject(page);
  await discard(page).click();
  await expect(page).toHaveURL(AI_SETTINGS_OF_CHECKOUT);
  expect(await sent(page, 'POST', CREATES)).toHaveLength(0);
});

test('browser Back from a dirty editor asks, and discarding returns to the list', async ({
  page,
}) => {
  await open(page, PROFILES, [WRITER]);
  await page.locator(`[data-role-profile="${PAYMENTS}"]`).click();
  await page.locator(INSTRUCTIONS).fill('Back draft.');

  await page.evaluate(() => history.back());
  await discard(page).click();
  await expect(page.locator('[data-role-list]')).toBeVisible();
  expect(await sent(page, 'PUT', SAVES)).toHaveLength(0);
});
