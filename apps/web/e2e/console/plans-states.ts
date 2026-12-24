// Every state of the plans screen (`data-states` of 05-plans), plus the server answers only the built
// application can meet, and how to bring the app into each one.
import { expect, type Page } from '@playwright/test';

import { OperatorMock, refuse } from './operator-mock';
import { ORG } from './plans-mock';
import { CONSENT, consolePath, DIALOG, type Locale } from './states';

export interface PlanState {
  readonly id: string;
  /** The prototype `state` value this one is compared with; absent for app-only states. */
  readonly prototype?: string;
  drive(page: Page, mock: OperatorMock, locale: Locale): Promise<void>;
}

/** Text of the fake server that no language translates. */
export const PLAN_DATA = /example-[a-z]+|Example (starter|team|scale)|New plan…$/g;

const banner = (page: Page, tone: string) => page.locator(`ops-banner [data-tone="${tone}"]`);
const catalogRows = (page: Page) => page.locator('ops-plan-catalog tbody tr');
export const ORG_SELECT = '#assignment-org';
export const PLAN_SELECT = '#assignment-plan';
export const REVIEW = '#assignment-review';
export const RESULTS = '#plan-field-results';
export const PUBLISH = 'ops-publish-plan button[type="submit"]';

export async function openPlans(page: Page, locale: Locale): Promise<void> {
  await page.goto(consolePath(locale, 'plans'));
  await expect(page.locator(RESULTS)).toBeVisible();
  await expect(page.locator(`${ORG_SELECT}, ops-assignment-card ops-banner`)).toBeVisible();
}

async function choose(page: Page, select: string, option: string | RegExp): Promise<void> {
  await page.locator(select).click();
  await page.locator('hlm-select-item').filter({ hasText: option }).click();
  // The leaving list still covers what is under it.
  await expect(page.locator('hlm-select-item')).toHaveCount(0);
}

export async function openOrg(page: Page, locale: Locale): Promise<void> {
  await openPlans(page, locale);
  await choose(page, ORG_SELECT, ORG.slice(-12));
  await expect(page.locator('ops-assignment-change')).toBeVisible();
}

export async function review(page: Page, plan: string): Promise<void> {
  await choose(page, PLAN_SELECT, plan);
  await page.locator(REVIEW).click();
  await expect(page.locator(CONSENT)).toBeVisible();
}

async function confirmLast(page: Page): Promise<void> {
  await page.locator(`${CONSENT} button`).last().click();
  // The leaving dialog is still in the tree while it animates out.
  await expect(page.locator(CONSENT)).toHaveCount(0);
}

async function publish(page: Page, results: string): Promise<void> {
  await page.locator(RESULTS).fill(results);
  await page.locator(PUBLISH).click();
}

async function succeeded(page: Page): Promise<void> {
  await expect(banner(page, 'success').locator('h2')).toBeFocused();
}

async function stale(page: Page, mock: OperatorMock, locale: Locale): Promise<void> {
  await openPlans(page, locale);
  mock.plans.supersede('example-starter', 2_000);
  await publish(page, '1500');
  await expect(page.locator('ops-plan-notices table')).toBeVisible();
}

async function newPlan(page: Page, locale: Locale): Promise<void> {
  await openPlans(page, locale);
  await choose(page, '#plan-choice', /New plan|Gói mới/);
  await expect(page.locator('#plan-field-code')).toBeVisible();
}

async function fillNewPlan(page: Page): Promise<void> {
  await page.locator('#plan-field-code').fill('example-scale');
  await page.locator('#plan-field-label').fill('Example scale');
  await page.locator('#plan-field-ai-credit').fill('20000000');
  await publish(page, '20000');
}

const state = (id: string, prototype: string | null, drive: PlanState['drive']): PlanState => ({
  id: `plans-${id}`,
  ...(prototype === null ? {} : { prototype }),
  drive,
});

export const PLAN_STATES: readonly PlanState[] = [
  state('default', 'default', (page, _mock, locale) => openOrg(page, locale)),
  state('loading', 'loading', async (page, mock, locale) => {
    mock.script('planList', { kind: 'hold' });
    await page.goto(consolePath(locale, 'plans'));
    await expect(page.locator('app-loading-pattern')).toBeVisible();
  }),
  state('empty', 'empty', async (page, mock, locale) => {
    mock.plans.clear();
    await page.goto(consolePath(locale, 'plans'));
    await expect(page.locator('#plan-field-code')).toBeVisible();
    await choose(page, ORG_SELECT, ORG.slice(-12));
    await expect(page.locator('ops-assignment-change')).toBeVisible();
  }),
  state('error', 'error', async (page, mock, locale) => {
    mock.script('planList', refuse(503, 'dependency_unavailable'));
    await page.goto(consolePath(locale, 'plans'));
    await expect(page.locator('ops-load-failure h2')).toBeFocused();
  }),
  state('published-starter', 'published-starter', async (page, _mock, locale) => {
    await openPlans(page, locale);
    await publish(page, '1500');
    await succeeded(page);
  }),
  state('published', 'success', async (page, _mock, locale) => {
    await openPlans(page, locale);
    await choose(page, '#plan-choice', 'example-team');
    await publish(page, '6000');
    await succeeded(page);
  }),
  state('invalid', 'invalid', async (page, _mock, locale) => {
    await openPlans(page, locale);
    await publish(page, '1.5');
    await expect(page.locator(RESULTS)).toHaveAttribute('aria-invalid', 'true');
  }),
  state('server-invalid', null, async (page, mock, locale) => {
    await openPlans(page, locale);
    mock.script('planPublish', refuse(422, 'invalid_plan_label', { path: '/label' }));
    await publish(page, '1500');
    await expect(page.locator('#plan-field-label')).toHaveAttribute('aria-invalid', 'true');
  }),
  state('stale', 'stale', stale),
  state('stale-current', 'stale-current', async (page, mock, locale) => {
    await stale(page, mock, locale);
    await page.locator('ops-plan-notices button').first().click();
    await expect(banner(page, 'info')).toBeVisible();
  }),
  state('stale-kept', 'stale-kept', async (page, mock, locale) => {
    await stale(page, mock, locale);
    await page.locator('ops-plan-notices button').last().click();
    await expect(banner(page, 'info')).toBeVisible();
  }),
  state('stale-published', 'stale-published', async (page, mock, locale) => {
    await stale(page, mock, locale);
    await page.locator('ops-plan-notices button').last().click();
    await page.locator(PUBLISH).click();
    await succeeded(page);
  }),
  state('publish-refused', null, async (page, mock, locale) => {
    await openPlans(page, locale);
    mock.script('planPublish', refuse(403, 'forbidden'));
    await publish(page, '1500');
    await expect(banner(page, 'destructive')).toBeVisible();
  }),
  state('publish-unconfirmed', null, async (page, mock, locale) => {
    await openPlans(page, locale);
    mock.script('planPublish', { kind: 'lost' });
    await publish(page, '1500');
    await expect(banner(page, 'destructive')).toBeVisible();
  }),
  state('new-plan', 'new-plan', (page, _mock, locale) => newPlan(page, locale)),
  state('published-new', 'published-new', async (page, _mock, locale) => {
    await newPlan(page, locale);
    await fillNewPlan(page);
    await succeeded(page);
  }),
  state('history', null, async (page, _mock, locale) => {
    await openPlans(page, locale);
    await page
      .locator('ops-plan-catalog tbody tr')
      .filter({ hasText: 'example-team' })
      .getByRole('button')
      .click();
    await expect(page.locator('ops-plan-history tbody tr')).toHaveCount(3);
  }),
  state('no-grant', 'no-grant', async (page, mock, locale) => {
    mock.plans.grantExpiresAt = null;
    await openPlans(page, locale);
    await expect(catalogRows(page)).toHaveCount(2);
  }),
  state('org-unpicked', null, (page, _mock, locale) => openPlans(page, locale)),
  state('grant-expired', 'grant-expired', async (page, mock, locale) => {
    mock.plans.grantExpiresAt = '2030-01-12T14:05:00Z';
    await openOrg(page, locale);
    await mock.elapse(6 * 60_000);
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
  state('grant-expired-sending', null, async (page, mock, locale) => {
    mock.plans.grantExpiresAt = '2030-01-12T14:05:00Z';
    await openOrg(page, locale);
    let release = (): void => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    await page.route('**/plan-assignment', async (route) => {
      if (route.request().method() === 'PUT') await held;
      await route.fallback();
    });
    await review(page, 'example-starter');
    await confirmLast(page);
    await mock.elapse(6 * 60_000);
    await expect(banner(page, 'warning').locator('h2')).toBeVisible();
    release();
    // Either the answer or the request's own time limit comes first; both end in an outcome.
    await expect(page.locator('ops-assignment-card ops-banner h2').nth(1)).toBeFocused();
  }),
  state('read-needs-sign-in', null, async (page, mock, locale) => {
    mock.script('planAssignment', refuse(403, 'sign_in_required'));
    await openPlans(page, locale);
    await choose(page, ORG_SELECT, ORG.slice(-12));
    await page.locator(`${DIALOG} [data-cancel]`).click();
    await expect(page.locator(DIALOG)).toHaveCount(0);
    await expect(page.locator('#assignment-read')).toBeFocused();
  }),
  state('refused', 'refused', async (page, mock, locale) => {
    mock.script('planAssignment', refuse(403, 'forbidden'));
    await openPlans(page, locale);
    await choose(page, ORG_SELECT, ORG.slice(-12));
    await expect(page.locator('ops-assignment-card [data-tone="destructive"] h2')).toBeFocused();
  }),
  state('exhausted', 'exhausted', async (page, mock, locale) => {
    mock.plans.usage = { results: 5_000, credit: 5_200_000, ownCap: null };
    await openOrg(page, locale);
  }),
  state('own-cap', null, async (page, mock, locale) => {
    mock.plans.usage = { results: 1_200, credit: 1_200_000, ownCap: 2_000 };
    await openOrg(page, locale);
  }),
  state('unassigned', null, async (page, mock, locale) => {
    mock.plans.assigned = null;
    await openOrg(page, locale);
  }),
  state('current-chosen', null, async (page, _mock, locale) => {
    await openOrg(page, locale);
    await choose(page, PLAN_SELECT, 'example-team');
    await expect(page.locator(REVIEW)).toBeDisabled();
  }),
  state('confirm-assign', 'confirm-assign', async (page, _mock, locale) => {
    await openOrg(page, locale);
    await review(page, 'example-starter');
  }),
  state('assigned', 'assigned', async (page, _mock, locale) => {
    await openOrg(page, locale);
    await review(page, 'example-starter');
    await confirmLast(page);
    await succeeded(page);
  }),
  state('assign-stale', null, async (page, mock, locale) => {
    await openOrg(page, locale);
    mock.script('planAssign', refuse(412, 'precondition_failed'));
    await review(page, 'example-starter');
    await confirmLast(page);
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
  state('assign-refused', null, async (page, mock, locale) => {
    await openOrg(page, locale);
    mock.script('planAssign', refuse(409, 'plan_usage_unreconciled'));
    await review(page, 'example-starter');
    await confirmLast(page);
    await expect(page.locator('ops-assignment-change ops-banner')).toBeVisible();
  }),
  state('assign-unconfirmed', null, async (page, mock, locale) => {
    await openOrg(page, locale);
    mock.script('planAssign', { kind: 'lost' });
    await review(page, 'example-starter');
    await confirmLast(page);
    await expect(page.locator('ops-assignment-change ops-banner')).toBeVisible();
  }),
  state('reauth-command', 'reauth-command', async (page, mock, locale) => {
    await openOrg(page, locale);
    await choose(page, PLAN_SELECT, 'example-starter');
    mock.recentSignIn = false;
    await page.locator(REVIEW).click();
    await expect(page.locator(DIALOG)).toBeVisible();
  }),
  state('expired', 'expired', async (page, mock, locale) => {
    await openPlans(page, locale);
    mock.endSession();
    await publish(page, '1500');
    await expect(banner(page, 'warning').locator('h2')).toBeFocused();
  }),
];
