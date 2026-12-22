// Jira, Linear and documents-only each reach a finished setup by keyboard, with CI left optional.
// Which requests step 2 sends is asserted against the real data service in the vitest suite.
import { expect, test, type Page } from '@playwright/test';

import { fixtureWrites } from './onboarding-connection-support';
import { enterMainByKeyboard, tabUntil } from './onboarding-keyboard';
import {
  ENABLE_GRANTS_TOGGLE,
  expectCurrentStep,
  expectStepDone,
  onboardingPath,
  seedQueryWith,
  shell,
  trackerConnectionsToggle,
  type StepNumber,
} from './onboarding-support';
import { LOCALES, withVariant, type ShellLocale } from './support';

const PATHS = [
  { source: 'documents', variant: 'empty' },
  { source: 'jira_cloud', variant: 'jira-active' },
  { source: 'linear', variant: 'empty,linear-active' },
] as const;

async function openSetup(page: Page, locale: ShellLocale, variant: string): Promise<void> {
  const query = seedQueryWith('onboarding-project', [
    ENABLE_GRANTS_TOGGLE,
    trackerConnectionsToggle(variant),
  ]);
  await page.goto(withVariant(onboardingPath(locale), query));
  await expect(shell(page)).toBeVisible();
  await expectCurrentStep(page, 3);
}

/** Tabs to a control and presses Enter, then asserts the step the wizard shows. */
async function pressControl(page: Page, testId: string, step: StepNumber): Promise<void> {
  await tabUntil(page, `[data-testid="${testId}"]`);
  await page.keyboard.press('Enter');
  await expectCurrentStep(page, step);
}

for (const locale of LOCALES) {
  for (const { source, variant } of PATHS) {
    test(`${source} reaches Open project by keyboard without CI — ${locale}`, async ({ page }) => {
      await openSetup(page, locale, variant);
      await enterMainByKeyboard(page);

      await pressControl(page, 'onboarding-select-step-2', 2);
      await expect(page.getByTestId(`onboarding-source-${source}`)).toBeChecked();
      await pressControl(page, 'onboarding-next', 3);
      await pressControl(page, 'onboarding-skip', 4);
      await pressControl(page, 'onboarding-skip', 5);
      expect(await fixtureWrites(page), 'choosing and skipping sent a command').toEqual([]);

      await pressControl(page, 'enable-collection-confirm', 5);
      await expect(page.getByTestId('onboarding-complete')).toBeVisible();
      await expectStepDone(page, 3, false);
      await expectStepDone(page, 4, false);
      await tabUntil(page, '[data-testid="onboarding-complete"]');
      expect(await fixtureWrites(page), 'only the activation may write').not.toContainEqual(
        expect.stringContaining('ingest-tokens'),
      );
    });
  }

  for (const { source, variant } of PATHS) {
    test(`a reload still shows ${source} selected — ${locale}`, async ({ page }) => {
      await openSetup(page, locale, variant);
      await page.reload();
      await expectCurrentStep(page, 3);
      await enterMainByKeyboard(page);
      await pressControl(page, 'onboarding-select-step-2', 2);

      await expect(page.getByTestId(`onboarding-source-${source}`)).toBeChecked();
      await expect(
        page.getByTestId('onboarding-work-source').locator('[data-source-state="active"]'),
      ).toHaveCount(source === 'documents' ? 0 : 1);
      expect(await fixtureWrites(page), 'reloading and viewing step 2 sent a command').toEqual([]);
    });
  }

  test(`choosing CI issues exactly one token — ${locale}`, async ({ page }) => {
    await openSetup(page, locale, 'empty');
    await enterMainByKeyboard(page);
    await pressControl(page, 'onboarding-select-step-2', 2);
    expect(await fixtureWrites(page), 'viewing step 2 sent a command').toEqual([]);

    await tabUntil(page, '[data-testid="onboarding-ci-toggle"]');
    await page.keyboard.press('Enter');
    await tabUntil(page, '[data-testid="connect-token-name"]');
    await page.keyboard.type('CI upload');
    await tabUntil(page, '[data-testid="connect-token-submit"]');
    await page.keyboard.press('Enter');

    await expect(page.getByTestId('connect-reveal')).toBeVisible();
    const writes = await fixtureWrites(page);
    expect(writes).toHaveLength(1);
    expect(writes[0]).toMatch(/^POST .*\/ingest-tokens$/);
  });
}
