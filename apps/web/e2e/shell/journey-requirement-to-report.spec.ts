// From an empty project to the report of a finished manual run, by name and without a raw id or a
// file. Every step after the first load stays in the app, so the fixture keeps what was made.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { localePath, LOCALES, ORG_ACME, PROJECT_STOREFRONT, withVariants } from './support';

const AUTHORING = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring`;
const EMPTY_PROJECT = [
  '?fixture.variant.listPermissions=manual-run-author',
  '?fixture.variant.listAuthoringTree=empty&fixture.variant.listManualCases=empty',
];
const AREA = 'Tài khoản';
const FEATURE = 'Đăng nhập';
const REQUIREMENT = 'Khách đăng nhập bằng email';
const RUN = 'Kiểm thử đăng nhập';

async function createFeatureAndRequirement(page: Page): Promise<void> {
  await page.locator('[data-authoring-project-empty] button').click();
  await page.locator('#tree-write-name').fill(AREA);
  await page.locator('#tree-write-feature').fill(FEATURE);
  await page.locator('[data-tree-write-submit]').click();
  await expect(page.locator('[data-tree-write-form]')).toHaveCount(0);

  await page.locator('a[href$="/authoring/requirements"]').first().click();
  await page.locator('a[href$="/requirements/new"]').first().click();
  await page.locator('#requirement-title').fill(REQUIREMENT);
  await page.locator('[data-feature-choose]').click();
  const picker = page.locator('[data-feature-tree]');
  await picker.locator('[data-disclosure]').first().click();
  await picker.locator('[data-scope]').filter({ hasText: FEATURE }).click();
  await page.locator('app-requirement-editor button[type="submit"]').click();
}

async function confirmRun(page: Page): Promise<void> {
  await page.locator('[data-generation-generate]').click();
  await page.locator('[data-preflight-confirm]').click();
}

async function acceptDrafts(page: Page): Promise<void> {
  await page.locator('[data-select-all]').click();
  await page.locator('[data-accept]').click();
  await expect(page.locator('[data-accepted]')).toBeVisible();
}

/** Drafted checklist items, then test cases from the items just applied. */
async function generateCases(page: Page): Promise<void> {
  await page.locator('[data-generate]').click();
  await expect(page.locator('[data-picked-requirement]')).toContainText(REQUIREMENT);
  await page.locator('[data-generation-analyse]').click();
  await confirmRun(page);
  await expect(page.locator('[data-draft]')).toHaveCount(2);
  await acceptDrafts(page);
  const applied = await page.locator('[data-accepted] li bdi').allInnerTexts();

  await page.locator('[data-stage-tab]').last().click();
  for (const title of applied) {
    await page.locator('[data-item]').filter({ hasText: title }).getByRole('checkbox').click();
  }
  await page.locator('[data-request-estimate]').click();
  await confirmRun(page);
  await expect(page.locator('[data-draft]')).toHaveCount(applied.length);
  await acceptDrafts(page);
}

/** Back to the requirement by name; a run started from it takes its linked cases. */
async function runBothCases(page: Page): Promise<void> {
  await page.locator('[data-generation-manual-header]').click();
  await page.locator('[data-authoring-requirements]').click();
  await page.getByRole('link', { name: REQUIREMENT }).click();
  await page.locator('[data-start-run]').click();
  await page.locator('#manual-run-name').fill(RUN);
  await page.locator('#manual-run-build').fill('storefront 2026.12.4');
  await page.locator('[data-start]').click();
  await expect(page.locator('[data-created]')).toBeVisible();
  await expect(page.locator('[data-rail] [data-row]')).toHaveCount(2);
  await expect(page.locator('#main-content')).toContainText('Enter the input');
  await expect(page.locator('#main-content')).toContainText('The outcome matches the requirement');
  await expect(page.locator('#main-content')).toContainText('Leave the screen');

  await page.locator('[data-result-buttons] [data-result="passed"]').click();
  await expect(page.locator('[data-rail] [data-row="1"] app-status-pill')).toBeVisible();
  await page.locator('[data-rail] [data-row="2"]').click();
  await page.locator('[data-result-buttons] [data-result="failed"]').click();
  await expect(page.locator('[data-rail] [data-row="2"] app-status-pill')).toBeVisible();

  await page.locator('[data-close-run]').click();
  await expect(page.locator('[data-close-confirm]')).not.toHaveAttribute('aria-disabled', 'true');
  await page.locator('[data-close-confirm]').click();
  await expect(page.locator('[data-receipt-heading]')).toBeVisible();
}

for (const locale of LOCALES) {
  test(`${locale}: a requirement becomes a finished manual run and its report`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(withVariants(localePath(locale, AUTHORING), EMPTY_PROJECT));

    await createFeatureAndRequirement(page);
    await generateCases(page);
    await runBothCases(page);

    await page.locator('[data-report-link]').click();
    await page.locator('[data-create]').click();
    await page.locator('[data-open]').click({ timeout: 30_000 });
    await expect(page.locator('#main-content')).toContainText(REQUIREMENT);
    await expectNoA11yViolations(page, `${locale} journey report`);

    await page.locator(`a[href$="/projects/${PROJECT_STOREFRONT}/overview"]`).first().click();
    const row = page.locator('[data-dashboard-manual-runs] [data-manual-run-row]').filter({
      hasText: RUN,
    });
    await expect(row.locator('app-status-pill')).toHaveText(locale === 'vi' ? 'Đã đóng' : 'Closed');
    await expect(row.locator('[data-count="passed"] dd')).toHaveText('1');
    await expect(row.locator('[data-count="failed"] dd')).toHaveText('1');
  });
}
