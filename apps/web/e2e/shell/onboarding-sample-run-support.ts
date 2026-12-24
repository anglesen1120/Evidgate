// The sample step against the fixtures build: the run moves only when a test says so
// (`fixture-onboarding-sample-run.ts`), and reads are counted from the fixture request log.

import { expect, type Page } from '@playwright/test';

import type {
  SampleRunFixtureDecision,
  SampleRunFixtureStage,
} from '../../src/app/core/dev-fixtures/fixture-onboarding-sample-run';
import { FIXTURE_REQUEST_LOG } from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  CREATED_PROJECT,
  expectCurrentStep,
  onboardingPath,
  seedQueryWith,
} from './onboarding-support';
import { type ShellLocale, withVariant } from './support';

export const SAMPLE_RUN_ID = '018f0000-0000-7000-8000-000000000021';

/** The wizard on step 3, over a project whose runs are under the test's control. */
export function sampleRunUrl(locale: ShellLocale, extra: readonly string[] = []): string {
  return withVariant(
    onboardingPath(locale, CREATED_PROJECT),
    seedQueryWith('onboarding-project', ['fixture.variant.listRuns=sample-run', ...extra]),
  );
}

export async function openSampleStep(
  page: Page,
  locale: ShellLocale = 'en',
  extra: readonly string[] = [],
): Promise<void> {
  await page.goto(sampleRunUrl(locale, extra));
  await expectCurrentStep(page, 3);
  await expect(statusCard(page)).toBeVisible();
}

export function statusCard(page: Page) {
  return page.getByTestId('onboarding-sample-status');
}

export async function moveRun(
  page: Page,
  stage: SampleRunFixtureStage,
  decision: SampleRunFixtureDecision = 'pending',
): Promise<void> {
  await page.evaluate(([next, verdict]) => window.evidgateSampleRunFixture?.set(next, verdict), [
    stage,
    decision,
  ] as const);
}

/** The followed run stays canceled and a newer one starts. */
export async function rerunSample(page: Page): Promise<void> {
  await page.evaluate(() => window.evidgateSampleRunFixture?.rerun());
}

/** The wizard moves at the store's cadence: 2 s at first, so one poll fits this wait. */
export async function expectStage(page: Page, stage: string): Promise<void> {
  await expect(statusCard(page)).toHaveAttribute('data-stage', stage, { timeout: 15_000 });
}

/** How many reads of the run (its list and its own document) the page has sent. */
export function runReads(page: Page): Promise<number> {
  return page.evaluate((key) => {
    const log = window[key] ?? [];
    return log.filter(
      (call) =>
        call.method === 'GET' &&
        /\/v1\/(projects\/[^/]+\/runs|runs\/[^/]+)$/.test(
          new URL(call.url, window.location.origin).pathname,
        ),
    ).length;
  }, FIXTURE_REQUEST_LOG);
}

/** How many times the page has asked for the run's frozen evidence revisions. */
export function revisionReads(page: Page): Promise<number> {
  return page.evaluate((key) => {
    const log = window[key] ?? [];
    return log.filter((call) => call.url.includes('/evidence-revisions')).length;
  }, FIXTURE_REQUEST_LOG);
}

export function issuedTokens(page: Page): Promise<number> {
  return page.evaluate(
    (key) =>
      (window[key] ?? []).filter(
        (call) => call.method !== 'GET' && call.url.includes('ingest-tokens'),
      ).length,
    FIXTURE_REQUEST_LOG,
  );
}

export async function setTabHidden(page: Page, hidden: boolean): Promise<void> {
  await page.evaluate((value) => {
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => value });
    document.dispatchEvent(new Event('visibilitychange'));
  }, hidden);
}

export async function expectNoHorizontalScroll(page: Page): Promise<void> {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow, 'the page scrolls sideways').toBeLessThanOrEqual(0);
}
