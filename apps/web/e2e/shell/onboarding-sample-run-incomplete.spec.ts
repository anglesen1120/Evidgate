// An incomplete run is finished but not whole: the step says so, shows what the server decided and
// lets the visitor go on.

import { expect, test } from '@playwright/test';

import { expectStage, moveRun, openSampleStep, statusCard } from './onboarding-sample-run-support';
import { expectCurrentStep, nextButton } from './onboarding-support';

test('an incomplete run is told apart from a complete one and opens Next', async ({ page }) => {
  await openSampleStep(page);
  await moveRun(page, 'incomplete', 'missing');
  await expectStage(page, 'incomplete');

  await expect(statusCard(page)).toContainText('Collection incomplete');
  await expect(statusCard(page)).not.toContainText('Collection complete');
  await expect(page.getByTestId('onboarding-sample-commands')).toHaveCount(0);
  await expect(page.getByTestId('onboarding-sample-run')).toContainText(/\bFAIL\b/);
  await expectCurrentStep(page, 3);
  await expect(nextButton(page)).toBeEnabled();

  await nextButton(page).click();
  await expectCurrentStep(page, 4);
  const pending = page.getByTestId('onboarding-step-pending');
  await expect(pending).toContainText('does not display a report comparison');
  await expect(pending).not.toContainText('open Runs');
  await expect(page.getByTestId('onboarding-pending-runs')).toHaveCount(0);
});

test('a finished run with no decision yet says so and offers to check again', async ({ page }) => {
  await openSampleStep(page);
  await moveRun(page, 'incomplete');
  await expectStage(page, 'incomplete');

  await expect(page.getByTestId('onboarding-sample-check')).toBeVisible();
  await expect(page.getByTestId('onboarding-sample-run')).not.toContainText(/\b(PASS|FAIL)\b/);
  await expect(statusCard(page)).not.toContainText('decision below');
  await page.getByTestId('onboarding-sample-check').click();
  await expect(page.getByTestId('onboarding-sample-announcement')).toContainText(
    'Checked. There is still no decision.',
  );
  await expect(page.getByTestId('onboarding-sample-check')).toBeFocused();

  await moveRun(page, 'incomplete', 'missing');
  await page.getByTestId('onboarding-sample-check').click();

  await expect(page.getByTestId('onboarding-sample-run')).toContainText(/\bFAIL\b/);
});
