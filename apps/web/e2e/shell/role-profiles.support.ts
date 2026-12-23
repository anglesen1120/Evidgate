// What both role-profile specs share: the two screens' addresses, the fixture sessions, the writes
// the fixture backend saw, and the check every reached state must pass.
import { expect, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { FIXTURE_REQUEST_LOG } from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

const PROJECT = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;
export const GENERATION = `${PROJECT}/generation`;
export const PROFILES = `${PROJECT}/ai-settings/role-profiles`;

export const PAYMENTS = '018f0000-0000-7000-8000-0000c1322001';
export const RETIRED = '018f0000-0000-7000-8000-0000c1322002';
export const CHECKLIST_ONLY = '018f0000-0000-7000-8000-0000c1322003';
/** The first platform seed of the templates list, written in Vietnamese for checklists. */
export const SEED = 'qa';

export const WRITER = '?fixture.variant.listPermissions=role-profiles-write';
export const variant = (operation: string, name: string): string =>
  `?fixture.variant.${operation}=${name}`;

export function open(
  page: Page,
  path: string,
  variants: readonly string[] = [],
  locale: ShellLocale = 'en',
) {
  return page.goto(withVariants(localePath(locale, path), variants));
}

export interface Sent {
  readonly key: string | undefined;
  readonly ifMatch: string | undefined;
  readonly body: Record<string, unknown>;
}

/** The writes of one kind the page sent, oldest first. */
export async function sent(page: Page, method: 'POST' | 'PUT', suffix: RegExp): Promise<Sent[]> {
  const records = await page.evaluate(
    (key) =>
      (window[key] ?? []).map(({ method: verb, url, headers, body }) => ({
        verb,
        path: new URL(url, location.origin).pathname,
        headers,
        body: typeof body === 'string' ? body : JSON.stringify(body ?? null),
      })),
    FIXTURE_REQUEST_LOG,
  );
  return records
    .filter((record) => record.verb === method && suffix.test(record.path))
    .map((record) => {
      const header = (name: string) =>
        Object.entries(record.headers).find(([key]) => key.toLowerCase() === name)?.[1][0];
      return {
        key: header('idempotency-key'),
        ifMatch: header('if-match'),
        body: JSON.parse(record.body) as Record<string, unknown>,
      };
    });
}

export async function choose(page: Page, trigger: string, option: string | RegExp): Promise<void> {
  await page.locator(trigger).click();
  await page.getByRole('option', { name: option }).click();
  await expect(page.getByRole('option')).toHaveCount(0);
}

/** A requirement and a feature, then the first estimate: the stage that holds the selector. */
export async function reachEstimate(page: Page): Promise<void> {
  await page.locator('textarea[name=requirement]').fill('Customers can pay an order by card.');
  await page.locator('app-generation-input-stage [role=combobox]').click();
  await page.getByRole('option').first().click();
  await page.locator('[data-generation-analyse]').click();
  await expect(page.locator('[data-generation-profile]')).toBeVisible();
}

export const PROFILE_SELECT = '[data-generation-profile-select] button';

/** No sideways scroll and no axe finding. The shell swaps layouts after a resize, so poll. */
export async function expectClean(page: Page, context: string): Promise<void> {
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth - innerWidth), {
      message: `${context}: the page scrolls sideways`,
    })
    .toBeLessThanOrEqual(0);
  await expectNoA11yViolations(page, context);
}

/** The reached state at the desktop and at the phone width; ends back on the desktop. */
export async function expectCleanAtBothWidths(page: Page, context: string): Promise<void> {
  await expectClean(page, `${context} 1440`);
  await page.setViewportSize({ width: 390, height: 844 });
  await expectClean(page, `${context} 390`);
  await page.setViewportSize({ width: 1440, height: 900 });
}

/** Tabs forward until the focused element matches, so the path is one a keyboard user has. */
export async function tabTo(page: Page, selector: string): Promise<void> {
  for (let step = 0; step < 90; step += 1) {
    await page.keyboard.press('Tab');
    if (await page.evaluate((s) => document.activeElement?.matches(s) === true, selector)) return;
  }
  throw new Error(`Tab never reached ${selector}`);
}
