// What the AI settings screen must never do: send before consent, send twice, or keep a typed key
// anywhere. Driven through the built application, with the keyboard where focus is the point.
import { expect, test, type Page } from '@playwright/test';

import { LARGE_MODEL, NEXT_MODEL, SMALL_MODEL, STOP_REASON } from './ai-mock';
import {
  CAP_FIELD,
  choose,
  confirmCap,
  KEY_FIELD,
  LARGE_FIELD,
  openAi,
  PUBLISH,
  publishKey,
  SAVE_CAP,
  saveCap,
  SMALL_FIELD,
  SWITCH_BUTTON,
} from './ai-states';
import { axeViolations, watchProblems } from './checks';
import { OperatorMock, refuse } from './operator-mock';
import { consent } from './sign-in-states';
import { CONSENT, DIALOG } from './states';

const MARKER = 'sk-test-e2e-typed-key-marker';

let problems: string[] = [];

test.beforeEach(async ({ page }) => {
  problems = await watchProblems(page);
});

test.afterEach(() => {
  expect(problems).toEqual([]);
});

const writes = (mock: OperatorMock) => mock.calls.filter((call) => !call.startsWith('GET'));

/** Everything the page keeps or shows: markup, input values, the address and browser storage. */
function exposed(page: Page): Promise<string> {
  return page.evaluate(() =>
    [
      document.documentElement.outerHTML,
      ...[...document.querySelectorAll('input, textarea')].map(
        (field) => (field as HTMLInputElement).value,
      ),
      window.location.href,
      JSON.stringify({ ...localStorage, ...sessionStorage }),
    ].join('\n'),
  );
}

test('consent comes first: Cancel holds focus, and Cancel or Escape send nothing', async ({
  page,
}) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  const dialog = page.getByRole('alertdialog', { name: 'Use a new API key?' });
  const cancel = dialog.getByRole('button', { name: 'Cancel' });

  for (const way of ['Enter', 'Escape']) {
    await publishKey(page, MARKER);
    await expect(cancel).toBeFocused();
    await expect(dialog).toContainText('every organization');
    await expect(page.locator(KEY_FIELD)).toHaveValue('');
    expect(await exposed(page)).not.toContain(MARKER);
    expect(writes(mock)).toEqual([]);

    await page.keyboard.press(way);

    await expect(dialog).toBeHidden();
    await expect(page.locator(PUBLISH)).toBeFocused();
  }

  await publishKey(page, MARKER);
  await expect(cancel).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');

  await expect(page.locator('ops-banner h2')).toHaveText('Published');
  expect(writes(mock)).toEqual(['PUT /internal/operator/settings/ai']);
  expect(await exposed(page)).not.toContain(MARKER);
});

test('a change without a secret publishes without a dialog', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');

  await choose(page, LARGE_FIELD, NEXT_MODEL);
  await page.locator(PUBLISH).click();

  await expect(page.locator('ops-banner h2')).toHaveText('Published');
  await expect(page.locator(CONSENT)).toHaveCount(0);
  expect(writes(mock)).toEqual(['PUT /internal/operator/settings/ai']);
});

test('the model list is chosen from the keyboard and is accessible while open', async ({
  page,
}) => {
  await OperatorMock.install(page);
  await openAi(page, 'en');

  await page.locator(SMALL_FIELD).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option', { name: SMALL_MODEL })).toBeVisible();
  await expect(page.getByRole('option')).toHaveCount(3);
  expect(await axeViolations(page)).toEqual([]);
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');

  await expect(page.locator(SMALL_FIELD)).toContainText(LARGE_MODEL);
  await expect(page.locator(SMALL_FIELD)).toBeFocused();
});

test('a stale publish leaves the key empty and sends nothing again', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  mock.ai.supersede(NEXT_MODEL);
  await publishKey(page, MARKER);
  await consent(page);
  await expect(page.locator('ops-conflict-panel table')).toBeVisible();

  await page.getByRole('button', { name: 'Keep my values and review' }).click();

  await expect(page.locator(KEY_FIELD)).toHaveValue('');
  await expect(page.locator(`${KEY_FIELD}-dropped`)).toBeVisible();
  expect(writes(mock)).toEqual(['PUT /internal/operator/settings/ai']);
  expect(await exposed(page)).not.toContain(MARKER);
});

test('a refused key says the one in use stays, and is not kept', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  mock.script(
    'aiModelsPublish',
    refuse(422, 'settings_check_failed', {
      path: '/secrets/provider_key',
      reason: 'not_verified',
    }),
  );

  await publishKey(page, MARKER);
  await consent(page);

  await expect(page.locator(`${KEY_FIELD}-error`)).toContainText('The key in use is unchanged');
  await expect(page.locator(KEY_FIELD)).toHaveValue('');
  expect(await exposed(page)).not.toContain(MARKER);
});

test('a refused cap raise stays in its panel', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  mock.script('aiCapPublish', refuse(403, 'billing_write_required'));

  await confirmCap(page, '90000000');

  await expect(page.locator('ops-banner h2')).toHaveText('You may not change the spend cap');
  await expect(page.locator(CAP_FIELD)).toHaveValue('90000000');
  await expect(page.locator(SWITCH_BUTTON)).toBeEnabled();
  mock.restore('aiCapPublish');
  await choose(page, LARGE_FIELD, NEXT_MODEL);
  await page.locator(PUBLISH).click();
  await expect(page.locator('ops-banner h2').first()).toHaveText('Published');
});

test('a cap save asks from Cancel, sends nothing until confirmed and returns the focus', async ({
  page,
}) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  const dialog = page.getByRole('alertdialog', { name: 'Save the new spend cap?' });
  const cancel = dialog.getByRole('button', { name: 'Cancel' });
  const save = page.locator(SAVE_CAP);

  for (const way of ['Enter', 'Escape']) {
    await saveCap(page, '0');
    await expect(cancel).toBeFocused();
    await expect(dialog).toContainText('now 25000000, new 0');
    await expect(dialog).toContainText('every AI call will be refused');
    expect(await axeViolations(page)).toEqual([]);
    expect(writes(mock)).toEqual([]);

    await page.keyboard.press(way);

    await expect(dialog).toBeHidden();
    await expect(save).toBeFocused();
    expect(writes(mock)).toEqual([]);
  }

  await page.keyboard.press('Enter');
  await expect(cancel).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');

  await expect(page.locator('ops-banner h2').first()).toHaveText('Spend cap saved');
  expect(writes(mock)).toEqual(['PUT /internal/operator/ai-spend/global-cap']);
});

test('stopping AI is confirmed from Cancel and returns the focus', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  const dialog = page.getByRole('alertdialog', { name: 'Stop AI for the whole platform?' });
  const cancel = dialog.getByRole('button', { name: 'Cancel' });
  const trigger = page.locator(SWITCH_BUTTON);

  await trigger.focus();
  await page.keyboard.press('Enter');
  await expect(cancel).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(trigger).toBeFocused();
  expect(writes(mock)).toEqual([]);

  await page.keyboard.press('Enter');
  await dialog.getByRole('textbox', { name: /^Reason/ }).fill(STOP_REASON);
  await dialog.getByRole('button', { name: 'Stop AI' }).click();

  await expect(page.locator('ops-banner h2')).toHaveText('AI is stopped platform-wide');
  await expect(page.locator('ops-banner')).toContainText(STOP_REASON);
  expect(writes(mock)).toEqual(['POST /internal/operator/healing/switch']);
});

test('restore preselects nothing, and a stale one does not turn AI on', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  mock.ai.stop();
  await openAi(page, 'en');
  await page.locator(SWITCH_BUTTON).click();
  const dialog = page.getByRole('alertdialog', { name: 'Restore AI?' });
  const restore = dialog.getByRole('button', { name: 'Restore AI' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expect(dialog.getByRole('radio', { checked: true })).toHaveCount(0);
  await expect(restore).toBeDisabled();

  mock.ai.stop();
  await dialog.getByRole('radio', { name: /^enabled/ }).check();
  await restore.click();

  await expect(page.getByText('The switch changed before your command')).toBeVisible();
  await expect(page.getByText('AI is stopped platform-wide')).toBeVisible();
  expect(writes(mock)).toEqual(['POST /internal/operator/healing/switch']);
});

test('an old sign-in asks for a new one before any consent', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openAi(page, 'en');
  mock.recentSignIn = false;

  await publishKey(page, MARKER);
  const dialog = page.getByRole('dialog', { name: 'Sign in again to change a secret' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await expect(page.locator(CONSENT)).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(page.locator(PUBLISH)).toBeFocused();

  await page.locator(SWITCH_BUTTON).click();
  await expect(page.locator(DIALOG)).toContainText('Sign in again to continue');
  await expect(page.locator(CONSENT)).toHaveCount(0);
  expect(writes(mock)).toEqual([]);
  expect(await exposed(page)).not.toContain(MARKER);
});
