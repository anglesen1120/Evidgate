// The screens driven from the keyboard alone: where the focus goes, and that it comes back.
import { expect, test, type Locator, type Page } from '@playwright/test';

import { watchProblems } from './checks';
import { OperatorMock } from './operator-mock';
import {
  clientField,
  openSignIn,
  publishButton,
  secretField,
  TYPED_SECRET,
} from './sign-in-states';
import { DIALOG, FIELD, OLDER, openSettings } from './states';

/** Tabs until `target` holds the focus; fails instead of looping when it is not in the tab order. */
async function tabTo(page: Page, target: Locator): Promise<void> {
  for (let press = 0; press < 60; press++) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target, 'reachable with Tab').toBeFocused();
}

let problems: string[] = [];

test.beforeEach(async ({ page }) => {
  problems = await watchProblems(page);
});

test.afterEach(() => {
  expect(problems).toEqual([]);
});

test('the skip link is the first stop and moves to the content', async ({ page }) => {
  await OperatorMock.install(page);
  await openSettings(page, 'en');
  const skip = page.getByRole('link', { name: 'Skip to content' });

  await page.keyboard.press('Tab');
  await expect(skip).toBeFocused();
  await expect(skip).toBeInViewport();
  await page.keyboard.press('Enter');

  await expect(page.locator('#content')).toBeFocused();
});

test('the narrow menu opens, and reaches the navigation', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await OperatorMock.install(page);
  await openSettings(page, 'en');
  const menu = page.locator('summary');
  const link = page.getByRole('link', { name: 'Settings and history' });
  await expect(link).toBeHidden();

  await tabTo(page, menu);
  await page.keyboard.press('Enter');

  await expect(link).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(link).toBeFocused();
});

test('paging the history keeps the focus on the pager, to the last page', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  mock.pageSize = 1;
  await openSettings(page, 'en');
  const older = page.locator(OLDER);

  await tabTo(page, older);
  await page.keyboard.press('Enter');
  await expect(page.locator('tbody tr')).toHaveCount(2);
  await expect(older).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator('tbody tr')).toHaveCount(3);

  await expect(older).toBeFocused();
  await expect(older).toHaveAttribute('aria-disabled', 'true');
  const asked = mock.calls.length;
  await page.keyboard.press('Enter');
  expect(mock.calls).toHaveLength(asked);
});

test('a revision opens, traps the focus and hands it back', async ({ page }) => {
  await OperatorMock.install(page);
  await openSettings(page, 'en');
  const view = page.getByRole('button', { name: 'View revision 2' });
  const dialog = page.getByRole('dialog', { name: 'Revision 2' });
  const close = dialog.getByRole('button', { name: 'Close' });

  await tabTo(page, view);
  await page.keyboard.press('Enter');
  await expect(close).toBeFocused();
  for (let press = 0; press < 6; press++) {
    await page.keyboard.press('Tab');
    await expect(page.locator(`${DIALOG} :focus`)).toHaveCount(1);
  }
  await page.keyboard.press('Escape');

  await expect(dialog).toBeHidden();
  await expect(view).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(close).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(view).toBeFocused();
});

test('copying a revision moves to the field and publishes nothing', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openSettings(page, 'en');

  await tabTo(page, page.getByRole('button', { name: 'View revision 2' }));
  await page.keyboard.press('Enter');
  await tabTo(page, page.getByRole('button', { name: 'Copy these values into the form' }));
  await page.keyboard.press('Enter');

  await expect(page.locator(FIELD)).toBeFocused();
  await expect(page.locator(FIELD)).toHaveValue('365');
  expect(mock.calls.filter((call) => call.startsWith('PUT'))).toEqual([]);
});

for (const way of ['Escape', 'Stay signed in'] as const) {
  test(`the expiry warning closes with ${way} and returns the focus`, async ({ page }) => {
    const mock = await OperatorMock.install(page);
    await openSettings(page, 'en');
    await tabTo(page, page.locator(FIELD));
    await mock.elapse(28 * 60_000 + 30_000);
    const dialog = page.getByRole('dialog', { name: 'Your session is about to expire' });
    const stay = dialog.getByRole('button', { name: 'Stay signed in' });

    await expect(stay).toBeFocused();
    await page.keyboard.press(way === 'Escape' ? 'Escape' : 'Enter');

    await expect(dialog).toBeHidden();
    await expect(page.locator(FIELD)).toBeFocused();
  });
}

for (const [choice, notice, days] of [
  ['Use the current values', 'The form shows the current values', '120'],
  ['Keep my values and review', 'Your values are still in the form', '180'],
] as const) {
  test(`a stale publish is settled with "${choice}"`, async ({ page }) => {
    const mock = await OperatorMock.install(page);
    await openSettings(page, 'en');
    mock.supersede(120);

    await tabTo(page, page.locator(FIELD));
    await page.keyboard.press('ControlOrMeta+a');
    await page.keyboard.type('180');
    await page.keyboard.press('Enter');
    const heading = page.locator('ops-conflict-panel h2');
    await expect(heading).toBeFocused();

    await tabTo(page, page.getByRole('button', { name: choice }));
    await page.keyboard.press('Enter');

    await expect(page.locator('ops-banner h2')).toBeFocused();
    await expect(page.locator('ops-banner h2')).toContainText(notice);
    await expect(page.locator(FIELD)).toHaveValue(days);
    expect(mock.calls.filter((call) => call.startsWith('PUT'))).toHaveLength(1);
  });
}

test('a sign-in again request starts on Cancel and returns the focus', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openSignIn(page, 'en');
  mock.recentSignIn = false;
  await tabTo(page, page.locator(secretField('google')));
  await page.keyboard.type(TYPED_SECRET);
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Sign in again to change a secret' });
  const cancel = dialog.getByRole('button', { name: 'Cancel' });

  await expect(cancel).toBeFocused();
  for (let press = 0; press < 4; press++) {
    await page.keyboard.press('Tab');
    await expect(page.locator(`${DIALOG} :focus`)).toHaveCount(1);
  }
  await page.keyboard.press('Escape');

  await expect(dialog).toBeHidden();
  await expect(page.locator(publishButton('google'))).toBeFocused();
  await expect(page.locator(secretField('google'))).toHaveValue('');
});

test('a stale sign-in publish is settled by keyboard and sends nothing again', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openSignIn(page, 'en');
  mock.signIn.supersede('google', 'their-client.apps.googleusercontent.com');
  await tabTo(page, page.locator(clientField('google')));
  await page.keyboard.press('ControlOrMeta+a');
  await page.keyboard.type('my-client.apps.googleusercontent.com');
  await tabTo(page, page.locator(secretField('google')));
  await page.keyboard.type(TYPED_SECRET);
  await page.keyboard.press('Enter');
  const consent = page.getByRole('alertdialog', { name: 'Use a new Google client secret?' });
  await expect(consent.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');
  await expect(page.locator('ops-conflict-panel h2')).toBeFocused();

  await tabTo(page, page.getByRole('button', { name: 'Keep my values and review' }));
  await page.keyboard.press('Enter');

  await expect(page.locator('ops-banner h2')).toBeFocused();
  await expect(page.locator(secretField('google'))).toHaveValue('');
  await expect(page.locator(`${secretField('google')}-dropped`)).toBeVisible();
  expect(mock.calls.filter((call) => call.startsWith('PUT'))).toHaveLength(1);
});

test('opening a revision empties a half-typed secret', async ({ page }) => {
  await OperatorMock.install(page);
  await openSignIn(page, 'en');
  await tabTo(page, page.locator(secretField('entra')));
  await page.keyboard.type(TYPED_SECRET);
  const view = page.locator('ops-revision-history tbody button').first();

  await tabTo(page, view);
  await page.keyboard.press('Enter');
  await page.keyboard.press('Escape');

  await expect(view).toBeFocused();
  await expect(page.locator(secretField('entra'))).toHaveValue('');
});

/** The focused element draws the product ring rather than the browser's own thin outline. */
async function expectProductRing(target: Locator): Promise<void> {
  await expect(target).toBeFocused();
  await expect(target).toHaveCSS('outline-style', 'solid');
  await expect(target).toHaveCSS('outline-width', '2px');
}

test('the shell draws the product focus ring', async ({ page }) => {
  await OperatorMock.install(page);
  await openSettings(page, 'en');
  const skip = page.getByRole('link', { name: 'Skip to content' });

  await page.keyboard.press('Tab');
  await expectProductRing(skip);
  await page.keyboard.press('Enter');
  await expectProductRing(page.locator('#content'));

  await openSettings(page, 'en');
  const link = page.getByRole('link', { name: 'Settings and history' });
  await tabTo(page, link);
  await expectProductRing(link);

  await page.setViewportSize({ width: 390, height: 844 });
  await openSettings(page, 'en');
  const menu = page.locator('summary');
  await tabTo(page, menu);
  await expectProductRing(menu);
});
