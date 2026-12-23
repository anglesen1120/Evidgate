// Every state of the AI settings screen (`data-states` of 03-ai-settings), plus what only the built
// application can meet: the consent dialog, the catalog cases and the switch's answers.
import { expect, type Page } from '@playwright/test';

import { LARGE_MODEL, NEXT_MODEL } from './ai-mock';
import { OperatorMock, refuse } from './operator-mock';
import { consent, TYPED_SECRET } from './sign-in-states';
import { CONSENT, consolePath, DIALOG, type Locale, type State } from './states';

export const KEY_FIELD = '#settings-field-ai-models-provider_key';
export const SMALL_FIELD = '#settings-field-ai-models-small_model';
export const LARGE_FIELD = '#settings-field-ai-models-large_model';
export const CAP_FIELD = '#settings-field-ai-cap-daily_cap_micro';
export const PUBLISH = `form:has(${KEY_FIELD}) button[type="submit"]`;
export const SAVE_CAP = `form:has(${CAP_FIELD}) button[type="submit"]`;
export const SWITCH_BUTTON = 'ops-ai-switch section button[hlmBtn]';

const banner = (page: Page, tone: string) => page.locator(`ops-banner [data-tone="${tone}"]`);

export async function openAi(page: Page, locale: Locale): Promise<void> {
  await page.goto(consolePath(locale, 'ai'));
  await expect(page.locator(KEY_FIELD)).toBeVisible();
  await expect(page.locator(CAP_FIELD)).toBeVisible();
  await expect(page.locator(SWITCH_BUTTON)).toBeVisible();
}

export async function publishKey(page: Page, secret = TYPED_SECRET): Promise<void> {
  await page.locator(KEY_FIELD).fill(secret);
  await page.locator(PUBLISH).click();
}

export async function saveCap(page: Page, value: string): Promise<void> {
  await page.locator(CAP_FIELD).fill(value);
  await page.locator(SAVE_CAP).click();
}

/** Saves a new cap and answers the question every such save asks. */
export async function confirmCap(page: Page, value: string): Promise<void> {
  await saveCap(page, value);
  await consent(page);
}

export async function choose(page: Page, field: string, model: string): Promise<void> {
  await page.locator(field).click();
  await page.getByRole('option', { name: model }).click();
}

async function conflict(page: Page, mock: OperatorMock, locale: Locale): Promise<void> {
  await openAi(page, locale);
  mock.ai.supersede(NEXT_MODEL);
  await choose(page, SMALL_FIELD, LARGE_MODEL);
  await publishKey(page);
  await consent(page);
  await expect(page.locator('ops-conflict-panel table')).toBeVisible();
}

async function settle(page: Page, mock: OperatorMock, locale: Locale, index: number) {
  await conflict(page, mock, locale);
  await page.locator('ops-conflict-panel button').nth(index).click();
  await expect(banner(page, 'info')).toBeVisible();
}

async function openSwitchDialog(page: Page): Promise<void> {
  await page.locator(SWITCH_BUTTON).click();
  await expect(page.locator(CONSENT)).toBeVisible();
}

function state(id: string, prototype: string | null, drive: State['drive']): State {
  return {
    id: `ai-${id}`,
    ...(prototype === null ? {} : { prototype: { page: '03-ai-settings', state: prototype } }),
    drive,
  };
}

const CARD_STATES: readonly State[] = [
  state('default', 'default', async (page, _mock, locale) => {
    await openAi(page, locale);
    await expect(page.locator('tbody tr')).toHaveCount(4);
  }),
  state('loading', 'loading', async (page, mock, locale) => {
    mock.script('aiOverview', { kind: 'hold' });
    await page.goto(consolePath(locale, 'ai'));
    await expect(page.locator('app-loading-pattern')).toBeVisible();
  }),
  state('empty', 'empty', async (page, mock, locale) => {
    mock.ai.clear();
    await openAi(page, locale);
  }),
  state('error', 'error', async (page, mock, locale) => {
    mock.script('aiOverview', refuse(503, 'unavailable'));
    await page.goto(consolePath(locale, 'ai'));
    await expect(banner(page, 'destructive').locator('h2')).toBeFocused();
  }),
  state('success', 'success', async (page, _mock, locale) => {
    await openAi(page, locale);
    await choose(page, LARGE_FIELD, NEXT_MODEL);
    await publishKey(page);
    await consent(page);
    await expect(banner(page, 'success').locator('h2')).toBeFocused();
    await expect(page.locator(KEY_FIELD)).toHaveValue('');
  }),
  state('success-cap', 'success-cap', async (page, _mock, locale) => {
    await openAi(page, locale);
    await confirmCap(page, '10000000');
    await expect(banner(page, 'success').locator('h2')).toBeFocused();
  }),
  state('invalid', 'invalid', async (page, mock, locale) => {
    await openAi(page, locale);
    mock.script(
      'aiModelsPublish',
      refuse(422, 'settings_check_failed', {
        path: '/secrets/provider_key',
        reason: 'not_verified',
      }),
    );
    await publishKey(page);
    await consent(page);
    await expect(page.locator(KEY_FIELD)).toHaveAttribute('aria-invalid', 'true');
    await saveCap(page, '-5');
    await expect(page.locator(CAP_FIELD)).toHaveAttribute('aria-invalid', 'true');
  }),
  state('refused', 'refused', async (page, mock, locale) => {
    mock.ai.canRaiseCap = false;
    await openAi(page, locale);
    mock.script('aiCapPublish', refuse(403, 'billing_write_required'));
    await confirmCap(page, '90000000');
    await expect(banner(page, 'destructive')).toBeVisible();
    await expect(page.locator(PUBLISH)).toBeEnabled();
  }),
  state('expired', 'expired', async (page, mock, locale) => {
    await openAi(page, locale);
    mock.endSession();
    await confirmCap(page, '10000000');
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
  state('consent', null, async (page, _mock, locale) => {
    await openAi(page, locale);
    await publishKey(page);
    await expect(page.locator(CONSENT)).toBeVisible();
  }),
  // The longer of the two wordings: a cap of 0 adds what it refuses.
  state('confirm-cap', null, async (page, _mock, locale) => {
    await openAi(page, locale);
    await saveCap(page, '0');
    await expect(page.locator(CONSENT)).toBeVisible();
  }),
  state('reauth', 'reauth', async (page, mock, locale) => {
    await openAi(page, locale);
    mock.recentSignIn = false;
    await publishKey(page);
    await expect(page.locator(DIALOG)).toBeVisible();
  }),
  state('no-catalog', null, async (page, mock, locale) => {
    mock.ai.catalog = [];
    await openAi(page, locale);
  }),
  state('model-outside-catalog', null, async (page, mock, locale) => {
    mock.ai.catalog = [LARGE_MODEL, NEXT_MODEL];
    await openAi(page, locale);
    await page.locator(PUBLISH).click();
    await expect(page.locator(SMALL_FIELD)).toHaveAttribute('aria-invalid', 'true');
  }),
  state('no-paid-provider', null, async (page, mock, locale) => {
    mock.ai.clear();
    mock.ai.provider = 'none';
    mock.ai.catalog = [];
    await openAi(page, locale);
    await expect(banner(page, 'info')).toBeVisible();
  }),
  state('stale', 'stale', conflict),
  state('stale-current', 'stale-current', (page, mock, locale) => settle(page, mock, locale, 0)),
  state('stale-kept', 'stale-kept', (page, mock, locale) => settle(page, mock, locale, 1)),
  state('stale-published', 'stale-published', async (page, mock, locale) => {
    await settle(page, mock, locale, 1);
    await page.locator(PUBLISH).click();
    await expect(banner(page, 'success')).toBeVisible();
  }),
];

const SWITCH_STATES: readonly State[] = [
  state('stopped', 'stopped', async (page, mock, locale) => {
    mock.ai.stop();
    await openAi(page, locale);
    await expect(banner(page, 'warning')).toBeVisible();
  }),
  state('shadow', 'shadow', async (page, mock, locale) => {
    mock.ai.setSwitch('shadow', null, '2030-01-11T16:00:00Z');
    await openAi(page, locale);
  }),
  state('confirm-disable', 'confirm-disable', async (page, _mock, locale) => {
    await openAi(page, locale);
    await openSwitchDialog(page);
  }),
  state('confirm-restore', 'confirm-restore', async (page, mock, locale) => {
    mock.ai.stop();
    await openAi(page, locale);
    await openSwitchDialog(page);
  }),
  state('confirm-restore-no-enable', null, async (page, mock, locale) => {
    mock.ai.stop();
    mock.ai.canEnable = false;
    await openAi(page, locale);
    await openSwitchDialog(page);
  }),
  state('reauth-command', 'reauth-command', async (page, mock, locale) => {
    await openAi(page, locale);
    mock.recentSignIn = false;
    await page.locator(SWITCH_BUTTON).click();
    await expect(page.locator(DIALOG)).toBeVisible();
    await expect(page.locator(CONSENT)).toHaveCount(0);
  }),
  state('stopped-by-command', null, async (page, _mock, locale) => {
    await openAi(page, locale);
    await openSwitchDialog(page);
    await consent(page);
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
  state('restored', null, async (page, mock, locale) => {
    mock.ai.stop();
    await openAi(page, locale);
    await openSwitchDialog(page);
    await page.locator(`${CONSENT} input[value="shadow"]`).check();
    await consent(page);
    await expect(banner(page, 'success').locator('h2')).toBeFocused();
  }),
  state('switch-changed', null, async (page, mock, locale) => {
    await openAi(page, locale);
    mock.ai.setSwitch('shadow', null, '2030-01-12T13:59:00Z');
    await openSwitchDialog(page);
    await consent(page);
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
  state('switch-unconfirmed', null, async (page, mock, locale) => {
    await openAi(page, locale);
    mock.script('aiSwitch', { kind: 'lost' });
    await openSwitchDialog(page);
    await consent(page);
    await expect(banner(page, 'destructive')).toBeVisible();
  }),
];

export const AI_STATES: readonly State[] = [...CARD_STATES, ...SWITCH_STATES];
