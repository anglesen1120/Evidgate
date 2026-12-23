// The role profile screens in a real browser over the fixtures build: every state of the list, the
// editor and the history, the refusals that must keep a draft, and the keyboard paths.
import { expect, test, type Locator, type Page } from '@playwright/test';
import { seedStoredTheme, withVariants } from './support';
import {
  choose,
  expectClean,
  expectCleanAtBothWidths,
  open,
  PAYMENTS,
  PROFILES,
  RETIRED,
  SEED,
  sent,
  tabTo,
  variant,
  WRITER,
} from './role-profiles.support';

const EDITOR = `${PROFILES}/${PAYMENTS}`;
const SAVES = /\/role-profiles\/[^/]+$/;
const INSTRUCTIONS = '#role-instructions';
const SAVE = '[data-role-save]';
const STATUS = '[data-role-status]';
const LEAVE_STAY = '[data-leave-cancel]';

/** An open dialog must survive the resize, so the phone width is checked with it on screen. */
async function expectDialogClean(page: Page, dialog: Locator, context: string): Promise<void> {
  await expect(dialog).toBeVisible();
  await expectClean(page, `${context} 1440`);
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(dialog).toBeVisible();
  await expectClean(page, `${context} 390`);
  await page.setViewportSize({ width: 1440, height: 900 });
}

const openWriter = (page: Page, path: string, variants: readonly string[] = []) =>
  open(page, path, [WRITER, ...variants]);

async function fillNewProfile(page: Page): Promise<void> {
  await page.locator('#role-name').fill('Refund QA');
  await choose(page, '#role-language', 'English');
  await page.locator('#role-kind-checklist').click();
  await page.locator(INSTRUCTIONS).fill('Cover refunds first.');
}

const LIST_STATES = [
  { name: 'loaded', variants: [], shows: `[data-role-profile="${PAYMENTS}"]` },
  {
    name: 'empty',
    variants: [
      variant('listProjectRoleProfiles', 'empty'),
      variant('listRolePromptTemplates', 'empty'),
    ],
    shows: '[data-role-seeds-empty]',
  },
  {
    name: 'error',
    variants: [variant('listProjectRoleProfiles', 'unavailable')],
    shows: '[data-role-list] :text("Service unavailable")',
  },
  {
    name: '403',
    variants: [variant('listProjectRoleProfiles', 'forbidden')],
    shows: '[data-role-list] :text("Not authorized")',
  },
  {
    name: 'seeds error',
    variants: [variant('listRolePromptTemplates', 'unavailable')],
    shows: '[data-role-seeds] :text("Service unavailable")',
  },
] as const;

for (const state of LIST_STATES) {
  test(`list ${state.name} is shown at both widths`, async ({ page }) => {
    await openWriter(page, PROFILES, state.variants);
    await expect(page.locator(state.shows).first()).toBeVisible();
    await expect(page.locator('[data-role-list] app-data-table-pager')).toHaveCount(
      state.name === 'error' || state.name === '403' ? 0 : 1,
    );
    await expectCleanAtBothWidths(page, `list ${state.name}`);
  });
}

const WIDTHS = [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
] as const;

for (const size of WIDTHS) {
  test(`list loading is announced before the rows arrive at ${size.width}`, async ({ page }) => {
    await page.setViewportSize(size);
    await openWriter(page, PROFILES, ['?fixture.latency=1500']);
    await expect(page.locator('[data-role-list] .loading-row').first()).toBeVisible({
      timeout: 20_000,
    });
    await expectClean(page, `list loading ${size.width}`);
    await expect(page.locator(`[data-role-profile="${PAYMENTS}"]`)).toBeVisible({
      timeout: 15_000,
    });
  });

  test(`editor loading is shown before the profile arrives at ${size.width}`, async ({ page }) => {
    await page.setViewportSize(size);
    await openWriter(page, EDITOR, ['?fixture.latency=1500']);
    await expect(page.locator('app-role-profile-editor-page [aria-busy=true]').first()).toBeVisible(
      {
        timeout: 20_000,
      },
    );
    await expectClean(page, `editor loading ${size.width}`);
    await expect(page.locator('[data-role-history-tab]')).toBeVisible({ timeout: 15_000 });
  });

  test(`history loading is shown before the versions arrive at ${size.width}`, async ({ page }) => {
    await page.setViewportSize(size);
    await openWriter(page, EDITOR, ['?fixture.latency=2000']);
    await page.locator('[data-role-history-tab]').click({ timeout: 15_000 });
    await expect(page.locator('[data-role-history] [aria-busy=true]').first()).toBeVisible();
    await expectClean(page, `history loading ${size.width}`);
  });
}

test('a retired profile is marked, and a reader cannot create or clone', async ({ page }) => {
  await open(page, PROFILES);
  await expect(page.locator('[data-role-retired="true"]')).toHaveText(/Retired/);
  await expect(page.locator('[data-role-new]')).toBeDisabled();
  await expect(page.locator('[data-role-denied]')).toContainText('project:write');
  await expect(page.locator('[data-role-seed-clone]').first()).toBeDisabled();
  await expectCleanAtBothWidths(page, 'list without write');
});

test('below the desktop width the list offers no create or clone', async ({ page }) => {
  await openWriter(page, PROFILES);
  await expect(page.locator(`[data-role-profile="${PAYMENTS}"]`)).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(page.locator('[data-role-new]')).toHaveCount(0);
  await expect(page.locator('[data-role-seed-clone]')).toHaveCount(0);
  await expectClean(page, 'list narrow');
});

test('cloning a seed opens the copy and says it was created', async ({ page }) => {
  await openWriter(page, PROFILES);
  await page.locator(`[data-role-seed-code="${SEED}"] [data-role-seed-clone]`).first().click();
  await expect(page).toHaveURL(/role-profiles\/[0-9a-f-]{36}$/);
  await expect(page.locator(STATUS)).toContainText('created as version 1');
  await expectCleanAtBothWidths(page, 'cloned profile');
});

for (const refusal of [
  { as: 'quota', says: /limit|20/i },
  { as: 'secret', says: /secret/i },
] as const) {
  test(`a clone refused for ${refusal.as} says why and stays on the list`, async ({ page }) => {
    await openWriter(page, PROFILES, [variant('createProjectRoleProfile', refusal.as)]);
    await page.locator('[data-role-seed-clone]').first().click();
    await expect(page.locator('[data-role-seeds] [data-role-clone-error]')).toContainText(
      refusal.says,
    );
    await expect(page).toHaveURL(/role-profiles(\?|$)/);
    await expectCleanAtBothWidths(page, `clone ${refusal.as}`);
  });
}

test('a new profile reports missing and over-long fields, then is created', async ({ page }) => {
  await openWriter(page, `${PROFILES}/new`);
  await expect(page.locator('[data-role-form]')).toBeVisible();
  await expectCleanAtBothWidths(page, 'new profile empty');
  await page.locator(SAVE).click();
  await expect(page.locator('#role-error-summary')).toBeVisible();
  await expectCleanAtBothWidths(page, 'new profile missing fields');
  await page.locator('#role-name').fill('z'.repeat(200));
  await expect(page.locator('[data-role-limit-status]')).toContainText('limit exceeded');
  await expectCleanAtBothWidths(page, 'new profile over limit');
  await fillNewProfile(page);
  await page.locator(SAVE).click();
  await expect(page.locator(STATUS)).toContainText('created as version 1');
});

for (const refusal of [
  { as: 'secret', says: /secret/i },
  { as: 'quota', says: /limit|20/i },
] as const) {
  test(`a create refused for ${refusal.as} shows the reason and keeps the draft`, async ({
    page,
  }) => {
    await openWriter(page, `${PROFILES}/new`, [variant('createProjectRoleProfile', refusal.as)]);
    await fillNewProfile(page);
    await page.locator(SAVE).click();
    await expect(page.locator('app-role-profile-form')).toContainText(refusal.says);
    await expect(page.locator(INSTRUCTIONS)).toHaveValue('Cover refunds first.');
    await expectCleanAtBothWidths(page, `create ${refusal.as}`);
  });
}

const EDITOR_STATES = [
  { name: 'success', path: EDITOR, variants: [], shows: SAVE },
  {
    name: 'retired',
    path: `${PROFILES}/${RETIRED}`,
    variants: [],
    shows: '[data-role-retire="reactivate"]',
  },
  {
    name: 'error',
    path: EDITOR,
    variants: [variant('getProjectRoleProfile', 'unavailable')],
    shows: 'app-role-profile-editor-page :text("Service unavailable")',
  },
  {
    name: '403',
    path: EDITOR,
    variants: [variant('getProjectRoleProfile', 'forbidden')],
    shows: 'app-role-profile-editor-page app-forbidden-pattern',
  },
  {
    name: 'not found',
    path: EDITOR,
    variants: [variant('getProjectRoleProfile', 'not-found')],
    shows: 'app-role-profile-editor-page app-not-found-pattern',
  },
] as const;

for (const state of EDITOR_STATES) {
  test(`editor ${state.name} is shown at both widths`, async ({ page }) => {
    await openWriter(page, state.path, state.variants);
    await expect(page.locator(state.shows).first()).toBeVisible();
    await expectCleanAtBothWidths(page, `editor ${state.name}`);
  });
}

test('below the desktop width the editor is read-only and keeps the draft', async ({ page }) => {
  await openWriter(page, EDITOR);
  await page.locator(INSTRUCTIONS).fill('A draft that must survive.');
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(page.locator('[data-role-read-only]')).toBeVisible();
  await expect(page.locator('[data-role-draft-retained]')).toBeVisible();
  await expect(page.locator(SAVE)).toHaveCount(0);
  await expectClean(page, 'editor narrow with draft');
  await page.setViewportSize({ width: 1440, height: 900 });
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('A draft that must survive.');
});

test('saving appends a version; saving the same content again changes nothing', async ({
  page,
}) => {
  await openWriter(page, EDITOR);
  await page.locator(INSTRUCTIONS).fill('Cover refunds and chargebacks.');
  await page.locator(SAVE).click();
  await expect(page.locator(STATUS)).toContainText('Saved as version 3');
  await expectCleanAtBothWidths(page, 'editor saved');
  await page.locator(SAVE).click();
  await expect(page.locator(STATUS)).toContainText('No changes');
  await expectClean(page, 'editor no-op save');
  const saves = await sent(page, 'PUT', SAVES);
  expect(saves.map((save) => save.ifMatch)).toEqual(['"2"', '"3"']);
});

test('a save lost to the server is retried with the same Idempotency-Key', async ({ page }) => {
  await openWriter(page, EDITOR, [variant('saveProjectRoleProfile', 'unavailable')]);
  await page.locator(INSTRUCTIONS).fill('Cover refunds and chargebacks.');
  await page.locator(SAVE).click();
  await expect(page.locator('[data-role-save-error]')).toContainText('Your draft is unchanged');
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('Cover refunds and chargebacks.');
  await expectCleanAtBothWidths(page, 'editor save unavailable');
  await page.locator(SAVE).click();
  await expect.poll(async () => (await sent(page, 'PUT', SAVES)).length).toBe(2);
  const [first, second] = await sent(page, 'PUT', SAVES);
  expect(first?.key).toBeTruthy();
  expect(second?.key).toBe(first?.key);
  expect(second?.body).toEqual(first?.body);
});

test('a secret in the instructions is refused with the reason and the draft stays', async ({
  page,
}) => {
  await openWriter(page, EDITOR, [variant('saveProjectRoleProfile', 'secret')]);
  await page.locator(INSTRUCTIONS).fill('Sign in with token fake-value-for-test.');
  await page.locator(SAVE).click();
  await expect(page.locator('[data-role-form]')).toContainText(/appears to contain a secret/);
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('Sign in with token fake-value-for-test.');
  await expectCleanAtBothWidths(page, 'editor secret refusal');
});

test('a 412 keeps the draft, shows the conflict and loads the current version', async ({
  page,
}) => {
  await openWriter(page, EDITOR, [variant('saveProjectRoleProfile', 'conflict')]);
  await page.locator(INSTRUCTIONS).fill('My own wording.');
  await page.locator(SAVE).click();
  const dialog = page.getByRole('dialog').or(page.getByRole('alertdialog'));
  await expectDialogClean(page, dialog, 'editor conflict dialog');
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(page.locator('[data-role-conflict-notice]')).toBeVisible();
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('My own wording.');
  await expectCleanAtBothWidths(page, 'editor stale');
  await page.locator('[data-role-review-conflict]').click();
  await expect(dialog).toBeVisible();
});

test('retiring asks first, and a retired profile can be reactivated', async ({ page }) => {
  await openWriter(page, EDITOR);
  await page.locator('[data-role-retire="retire"]').click();
  await expect(page.locator('[data-role-retire-cancel]')).toBeFocused();
  await expectClean(page, 'retire confirmation 1440');
  // Retiring is a desktop action: a phone width withdraws the confirmation.
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(page.locator('[data-role-read-only]')).toBeVisible();
  await expectClean(page, 'retire confirmation withdrawn 390');
  await page.setViewportSize({ width: 1440, height: 900 });
  await expect(page.locator(STATUS)).toHaveText('');
  await page.locator('[data-role-retire="retire"]').click();
  await page.locator('[data-role-retire-confirm]').click();
  await expect(page.locator(STATUS)).toContainText('retired in version 3');
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expectCleanAtBothWidths(page, 'editor retired outcome');
  await page.locator('[data-role-retire="reactivate"]').click();
  await page.locator('[data-role-retire-confirm]').click();
  await expect(page.locator(STATUS)).toContainText('reactivated in version 4');
});

test('leaving with unsaved text asks first and staying keeps it', async ({ page }) => {
  await openWriter(page, EDITOR);
  await page.locator(INSTRUCTIONS).fill('Unsaved wording.');
  await page.locator('[data-role-back]').click();
  await expectDialogClean(page, page.getByRole('alertdialog'), 'leave dialog');
  await page.locator(LEAVE_STAY).click();
  await expect(page).toHaveURL(new RegExp(PAYMENTS));
  await expect(page.locator(INSTRUCTIONS)).toHaveValue('Unsaved wording.');
  const prevented = await page.evaluate(() => {
    const event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    return event.defaultPrevented;
  });
  expect(prevented).toBe(true);
});

test('history shows versions, one version and a comparison', async ({ page }) => {
  await openWriter(page, EDITOR);
  await page.locator('[data-role-history-tab]').click();
  await expect(page.locator('[data-role-version-view="1"]')).toBeVisible();
  await expectCleanAtBothWidths(page, 'history');
  await page.locator('[data-role-version-view="1"]').click();
  await expect(page.locator('[data-role-version-detail]')).toContainText('Version 1');
  await expectCleanAtBothWidths(page, 'history version');
  await page.locator('[data-role-version-select="1"]').click();
  await page.locator('[data-role-version-compare="2"]').click();
  await expect(page.locator('[data-role-diff]')).toContainText('Version 1');
  await expectCleanAtBothWidths(page, 'history comparison');
});

test('a failed history read says so and offers no pager', async ({ page }) => {
  await openWriter(page, EDITOR, [variant('listProjectRoleProfileVersions', 'unavailable')]);
  await page.locator('[data-role-history-tab]').click();
  await expect(page.locator('[data-role-history]')).toContainText('Service unavailable');
  await expect(page.locator('[data-role-history] app-data-table-pager')).toHaveCount(0);
  await expectCleanAtBothWidths(page, 'history error');
});

for (const locale of ['vi', 'en'] as const) {
  for (const theme of ['light', 'dark'] as const) {
    test(`${locale} ${theme}: list, new, editor and history are axe clean`, async ({ page }) => {
      await seedStoredTheme(page, theme);
      await page.goto(withVariants(`/${locale}${PROFILES}`, [WRITER]));
      await expect(page.locator(`[data-role-profile="${PAYMENTS}"]`)).toBeVisible();
      await expectCleanAtBothWidths(page, `${locale} ${theme} list`);
      await page.locator(`[data-role-profile="${PAYMENTS}"]`).click();
      await expect(page.locator(SAVE)).toBeVisible();
      await expectCleanAtBothWidths(page, `${locale} ${theme} editor`);
      await page.locator('[data-role-history-tab]').click();
      await expect(page.locator('[data-role-version-view="1"]')).toBeVisible();
      await expectCleanAtBothWidths(page, `${locale} ${theme} history`);
      await page.goto(withVariants(`/${locale}${PROFILES}/new`, [WRITER]));
      await expect(page.locator(SAVE)).toBeVisible();
      await expectCleanAtBothWidths(page, `${locale} ${theme} new profile`);
    });
  }
}

test('save, retire, conflict and leave work with the keyboard alone', async ({ page }) => {
  await openWriter(page, EDITOR, [variant('saveProjectRoleProfile', 'conflict')]);
  await expect(page.locator(SAVE)).toBeVisible();
  await tabTo(page, INSTRUCTIONS);
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('Typed by keyboard.');
  await tabTo(page, SAVE);
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog').or(page.getByRole('alertdialog'));
  await expect(dialog).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(page.locator(SAVE)).toBeFocused();
  await tabTo(page, '[data-role-review-conflict]');
  await page.keyboard.press('Enter');
  await expect(dialog).toBeVisible();
  await tabTo(page, '[data-slot=dialog-footer] button.reload');
  await page.keyboard.press('Enter');
  await expect(dialog).toHaveCount(0);
  await expect(page.locator(INSTRUCTIONS)).not.toHaveValue('Typed by keyboard.');

  await tabTo(page, INSTRUCTIONS);
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('Unsaved by keyboard.');
  await tabTo(page, '[data-role-back]');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('alertdialog')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(page.locator('[data-role-back]')).toBeFocused();
  await page.keyboard.press('Enter');
  await tabTo(page, '[data-leave-discard]');
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/role-profiles(\?|$)/);
});

test('saving works with the keyboard alone', async ({ page }) => {
  await openWriter(page, EDITOR);
  await expect(page.locator(SAVE)).toBeVisible();
  await tabTo(page, INSTRUCTIONS);
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('Saved by keyboard.');
  await tabTo(page, SAVE);
  await page.keyboard.press('Enter');
  await expect(page.locator(STATUS)).toContainText('Saved as version 3');
  await expect(page.locator(SAVE)).toBeFocused();
});

test('retiring works with the keyboard alone and returns focus on cancel', async ({ page }) => {
  await openWriter(page, EDITOR);
  await expect(page.locator(SAVE)).toBeVisible();
  const retire = '[data-role-retire="retire"]';
  await tabTo(page, retire);
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-role-retire-cancel]')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page.locator(retire)).toBeFocused();
  await page.keyboard.press('Enter');
  await tabTo(page, '[data-role-retire-confirm]');
  await page.keyboard.press('Enter');
  await expect(page.locator(STATUS)).toContainText('retired in version 3');
  await expect(page.locator('[data-role-retire="reactivate"]')).toBeFocused();
  await page.keyboard.press('Enter');
  await tabTo(page, '[data-role-retire-confirm]');
  await page.keyboard.press('Enter');
  await expect(page.locator(STATUS)).toContainText('reactivated in version 4');
  await expect(page.locator('[data-role-retire="retire"]')).toBeFocused();
});

test('Save keeps focus and sends nothing more during the served retry wait', async ({ page }) => {
  await openWriter(page, EDITOR, [variant('saveProjectRoleProfile', 'unavailable')]);
  await expect(page.locator(SAVE)).toBeVisible();
  await tabTo(page, INSTRUCTIONS);
  await page.keyboard.type('More.');
  await tabTo(page, SAVE);
  await page.keyboard.press('Enter');
  await expect(page.locator(SAVE)).toHaveAttribute('aria-disabled', 'true');
  await expect(page.locator(SAVE)).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator(SAVE)).not.toHaveAttribute('aria-disabled', 'true');
  await expect(page.locator(SAVE)).toBeFocused();
  expect(await sent(page, 'PUT', SAVES)).toHaveLength(1);
});

test('Retire keeps focus and asks nothing during the served retry wait', async ({ page }) => {
  await openWriter(page, EDITOR, [variant('saveProjectRoleProfile', 'unavailable')]);
  await expect(page.locator(SAVE)).toBeVisible();
  const retire = page.locator('[data-role-retire="retire"]');
  await tabTo(page, '[data-role-retire="retire"]');
  await page.keyboard.press('Enter');
  await tabTo(page, '[data-role-retire-confirm]');
  await page.keyboard.press('Enter');
  await expect(retire).toHaveAttribute('aria-disabled', 'true');
  await expect(retire).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(retire).not.toHaveAttribute('aria-disabled', 'true');
  await expect(retire).toBeFocused();
  expect(await sent(page, 'PUT', SAVES)).toHaveLength(1);
});
