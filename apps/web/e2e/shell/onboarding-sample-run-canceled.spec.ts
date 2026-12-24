// A canceled run is never the sample run: the step waits again, says why and how to run again,
// keeps Next closed, and finishes with the next run that was not canceled.

import { expect, type Page, test } from '@playwright/test';

import {
  expectStage,
  moveRun,
  openSampleStep,
  rerunSample,
  statusCard,
} from './onboarding-sample-run-support';
import { expectCurrentStep, nextButton } from './onboarding-support';

async function expectCanceledWait(page: Page): Promise<void> {
  await expectStage(page, 'waiting');
  const note = page.getByTestId('onboarding-sample-canceled');
  await expect(note).toContainText('Run canceled');
  await expect(note).toContainText('first run that was not canceled');
  await expect(note).toContainText('Skip for now');
  await expect(page.getByTestId('onboarding-sample-commands')).toBeVisible();
  // This build serves no run screens, as production does, so nothing links to one.
  await expect(page.getByTestId('onboarding-sample-open-runs')).toHaveCount(0);
  await expect(page.getByTestId('onboarding-sample-run-id')).toHaveCount(0);
  await expect(statusCard(page)).not.toContainText('Collection');
  await expect(nextButton(page)).toBeDisabled();
  await expectCurrentStep(page, 3);
  await expect(page.getByTestId('onboarding-skip')).toBeVisible();
}

test('a run canceled while followed gives way to the next one', async ({ page }) => {
  await openSampleStep(page);
  await moveRun(page, 'running');
  await expectStage(page, 'running');
  await moveRun(page, 'canceled');
  await expectCanceledWait(page);

  await rerunSample(page);
  await expectStage(page, 'running');
  await expect(page.getByTestId('onboarding-sample-canceled')).toHaveCount(0);

  await moveRun(page, 'complete', 'pass');
  await expectStage(page, 'complete');
  await expect(nextButton(page)).toBeEnabled();
  await expectCurrentStep(page, 3);
  await expect(page.getByTestId('onboarding-sample-run-id')).toBeVisible();
  await expect(page.getByTestId('onboarding-sample-open-run')).toHaveCount(0);
});

test('a project whose only run was canceled resumes waiting at step 3', async ({ page }) => {
  await openSampleStep(page, 'en', ['fixture.sampleStage=canceled']);
  await expectCanceledWait(page);
});
