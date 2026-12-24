// Wizard step 3 in a real browser: it follows the first run not canceled, never creates one, never
// moves the wizard on, and reads only while someone is looking at an unfinished run.

import { expect, test } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  expectNoHorizontalScroll,
  expectStage,
  issuedTokens,
  moveRun,
  openSampleStep,
  revisionReads,
  runReads,
  SAMPLE_RUN_ID,
  setTabHidden,
  statusCard,
} from './onboarding-sample-run-support';
import { backButton, expectCurrentStep, nextButton } from './onboarding-support';
import { currentTheme, LOCALES, seedStoredTheme, THEMES } from './support';

test.describe('the sample run step follows the first run that was not canceled', () => {
  test('from no run to complete, with Next closed until the end and no auto-advance', async ({
    page,
  }) => {
    await openSampleStep(page);
    await expectStage(page, 'waiting');
    await expect(page.getByTestId('onboarding-sample-snippet')).toContainText('evidgate');
    await expect(nextButton(page)).toBeDisabled();

    for (const stage of ['created', 'queued', 'running', 'collecting'] as const) {
      await moveRun(page, stage);
      await expectStage(page, stage);
      await expect(nextButton(page)).toBeDisabled();
    }
    await expect(page.getByTestId('onboarding-sample-run-id')).toHaveText(SAMPLE_RUN_ID);
    const frozen = page.getByTestId('onboarding-sample-revision');
    await expect(frozen).toHaveCount(0);
    expect(await revisionReads(page)).toBe(0);

    await moveRun(page, 'complete', 'pass');
    await expectStage(page, 'complete');
    await expect(frozen).toHaveText('Revision 1 · frozen at 10/20/2026, 8:04 AM UTC');
    await expect(nextButton(page)).toBeEnabled();
    await expectCurrentStep(page, 3);
    await expect(page.getByTestId('onboarding-sample-announcement')).not.toBeEmpty();
    expect(await issuedTokens(page)).toBe(0);
  });

  test('shows the server decision for a failing run with missing evidence, and none before', async ({
    page,
  }) => {
    await openSampleStep(page);
    await moveRun(page, 'collecting');
    await expectStage(page, 'collecting');
    const step = page.getByTestId('onboarding-sample-run');
    await expect(step).not.toContainText(/\b(PASS|FAIL)\b/);

    await moveRun(page, 'incomplete', 'missing');
    await expectStage(page, 'incomplete');
    await expect(step).toContainText(/\bFAIL\b/);
    await expect(nextButton(page)).toBeEnabled();
  });

  test('stays on step 3 after a reload without issuing a token', async ({ page }) => {
    await openSampleStep(page, 'en', ['fixture.sampleStage=running']);
    await expectStage(page, 'running');

    await page.reload();

    await expectCurrentStep(page, 3);
    await expectStage(page, 'running');
    expect(await issuedTokens(page)).toBe(0);
  });
});

test.describe('the sample run step reads only while it is needed', () => {
  test.beforeEach(async ({ page }) => {
    await page.clock.install();
  });

  test('holds while the tab is hidden and resumes on return', async ({ page }) => {
    await openSampleStep(page, 'en', ['fixture.sampleStage=running']);
    await setTabHidden(page, true);
    const before = await runReads(page);
    await page.clock.runFor(60_000);
    expect(await runReads(page)).toBe(before);

    await setTabHidden(page, false);
    await expect.poll(() => runReads(page)).toBeGreaterThan(before);
  });

  test('stops when the visitor leaves the step', async ({ page }) => {
    await openSampleStep(page, 'en', ['fixture.sampleStage=running']);
    await backButton(page).click();
    await expectCurrentStep(page, 2);
    const before = await runReads(page);
    await page.clock.runFor(60_000);
    expect(await runReads(page)).toBe(before);
  });

  test('stops once the run is terminal', async ({ page }) => {
    await openSampleStep(page, 'en', ['fixture.sampleStage=running']);
    await moveRun(page, 'complete', 'pass');
    await page.clock.runFor(5_000);
    await expectStage(page, 'complete');
    const before = await runReads(page);
    await page.clock.runFor(60_000);
    expect(await runReads(page)).toBe(before);
  });

  test('says it stopped after 15 minutes and checks again on demand', async ({ page }) => {
    await openSampleStep(page);
    await page.clock.fastForward('16:00');
    await page.clock.runFor(15_000);
    await expect(page.getByTestId('onboarding-sample-stopped')).toBeVisible();
    const before = await runReads(page);

    await page.getByTestId('onboarding-sample-check').click();

    await expect.poll(() => runReads(page)).toBeGreaterThan(before);
    await expect(page.getByTestId('onboarding-sample-checking')).toBeVisible();
  });
});

test.describe('the sample run step is accessible and fits narrow screens', () => {
  for (const locale of LOCALES) {
    for (const theme of THEMES) {
      test(`waiting and finished states, ${locale} bundle, ${theme} tokens`, async ({ page }) => {
        await seedStoredTheme(page, theme);
        await openSampleStep(page, locale);
        expect(await currentTheme(page)).toBe(theme);
        await expectNoA11yViolations(page, `sample run waiting ${locale}/${theme}`);

        await moveRun(page, 'incomplete', 'missing');
        await expectStage(page, 'incomplete');
        // Next fades in as it unlocks; a scan mid-fade reads a blended colour.
        await expect(nextButton(page)).toBeEnabled();
        await expect
          .poll(() =>
            page.evaluate(
              () => document.getAnimations().filter((one) => one instanceof CSSTransition).length,
            ),
          )
          .toBe(0);
        await expectNoA11yViolations(page, `sample run incomplete ${locale}/${theme}`);
      });
    }

    test(`no horizontal scroll at 390 px, ${locale} bundle`, async ({ page }) => {
      await page.setViewportSize({ width: 390, height: 844 });
      await openSampleStep(page, locale);
      await expectNoHorizontalScroll(page);

      await moveRun(page, 'complete', 'missing');
      await expectStage(page, 'complete');
      await expect(statusCard(page)).toBeVisible();
      await expectNoHorizontalScroll(page);
    });
  }

  test('keeps keyboard focus in the step when the focused control goes away', async ({ page }) => {
    await openSampleStep(page);
    const copy = page.getByTestId('onboarding-sample-copy');
    await copy.focus();
    await expect(copy).toBeFocused();

    await moveRun(page, 'running');
    await expectStage(page, 'running');

    await expect(page.getByTestId('onboarding-sample-run')).toBeFocused();
  });
});
