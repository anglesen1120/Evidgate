// Filing from the attempt inspector of the review run-detail route: the action is offered for a
// failed attempt only, the inspector closes before the filing dialog opens, and focus returns to
// the row that opened it.
import { expect, test, type Locator, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import runDetail from '../../../../fixtures/web-api/run-detail/input.json';
import {
  announcer,
  dialog,
  dismiss,
  entry,
  filingCalls,
  FILER_GRANTS,
  primary,
  tabTo,
} from './tracker-filing.support';
import { variant } from './manual-runs.support';
import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

const STATUS: Readonly<Record<ShellLocale, { failed: string; passed: string }>> = {
  en: { failed: 'Failed', passed: 'Passed' },
  vi: { failed: 'Không đạt', passed: 'Đạt' },
};

// Whatever state a test ends in is one a person can be left in, so it is scanned too.
test.afterEach(async ({ page }) => {
  await expectNoA11yViolations(page, test.info().title);
});

async function openAttempts(page: Page, locale: ShellLocale, grants: string): Promise<void> {
  const path = localePath(
    locale,
    `/dev/run-detail/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/runs/${runDetail.body.run_id}`,
  );
  await page.goto(
    withVariants(path, [
      `?${grants}`,
      '?tab=attempts',
      '?fixture.variant.getRun=detail-ready',
      `?${variant('listTrackerConnections', 'jira-may-file')}`,
    ]),
  );
  await expect(page.locator('app-attempts-table')).toBeVisible();
}

function opener(page: Page, status: string): Locator {
  return page
    .locator('app-attempts-table [data-row-id]')
    .filter({ has: page.locator('[data-attempt-normalised]').getByText(status, { exact: true }) })
    .first()
    .locator('button[appRowAction]');
}

for (const locale of LOCALES) {
  test(`a failed attempt is filed from the inspector with the keyboard (${locale})`, async ({
    page,
  }) => {
    await openAttempts(page, locale, FILER_GRANTS);
    const row = opener(page, STATUS[locale].failed);
    await row.focus();
    await page.keyboard.press('Enter');

    const inspector = page.locator('app-attempt-inspector');
    await expect(inspector).toBeVisible();
    await tabTo(page, entry(page));
    await page.keyboard.press('Enter');

    await expect(inspector).toHaveCount(0);
    await expect(dialog(page).locator('app-filing-preview')).toBeFocused();
    await tabTo(page, primary(page));
    await page.keyboard.press('Enter');
    await expect(announcer(page)).toContainText('PAY-601');
    expect((await filingCalls(page)).creates).toHaveLength(1);

    await tabTo(page, dismiss(page));
    await page.keyboard.press('Enter');
    await expect(dialog(page)).toHaveCount(0);
    await expect(row).toBeFocused();
  });

  test(`a passed attempt offers no filing (${locale})`, async ({ page }) => {
    await openAttempts(page, locale, FILER_GRANTS);
    await opener(page, STATUS[locale].passed).click();
    await expect(page.locator('app-attempt-inspector')).toBeVisible();
    await expect(page.locator('app-attempt-filing, [data-file-bug]')).toHaveCount(0);
  });
}

test('without the right to file the inspector has no filing action', async ({ page }) => {
  await openAttempts(page, 'en', 'fixture.variant.listPermissions=manual-run-write');
  await opener(page, 'Failed').click();
  await expect(page.locator('app-attempt-inspector')).toBeVisible();
  await expect(page.locator('app-attempt-filing, [data-file-bug]')).toHaveCount(0);
});
