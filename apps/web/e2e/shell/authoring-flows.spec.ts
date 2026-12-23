// Authoring flows not already covered by the per-screen specs: the connected tree-to-editor save,
// and both generation preflights' estimate-before-request and refusal-blocks-request rules.
import { expect, test, type Page } from '@playwright/test';
import { FIXTURE_REQUEST_LOG } from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

const AUTHORING = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring`;
const GENERATION = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/generation`;
const ROOT = '018f0000-0000-7000-8000-000000000101';
const CASE_601 = '018f0000-0000-7000-8000-000000000601';

/** Counts `POST …/authoring/generations` (create), never the estimate path. */
async function createCalls(page: Page): Promise<number> {
  return page.evaluate(
    (key) =>
      (window[key] ?? []).filter((record) => {
        if (record.method !== 'POST') return false;
        const path = new URL(record.url, location.origin).pathname;
        return path.endsWith('/authoring/generations');
      }).length,
    FIXTURE_REQUEST_LOG,
  );
}

/** Every estimate and create POST path, in the order the page sent them. */
async function generationPosts(page: Page): Promise<readonly string[]> {
  return page.evaluate(
    (key) =>
      (window[key] ?? [])
        .filter((record) => {
          if (record.method !== 'POST') return false;
          const path = new URL(record.url, location.origin).pathname;
          return (
            path.endsWith('/authoring/generations') ||
            path.endsWith('/authoring/generations/estimate')
          );
        })
        .map((record) => new URL(record.url, location.origin).pathname),
    FIXTURE_REQUEST_LOG,
  );
}

/** Asserts the page estimated first and created nothing until the confirm, then created once. */
async function expectEstimateThenSingleCreate(page: Page, estimateAt: number): Promise<void> {
  await expect.poll(() => createCalls(page)).toBe(1);
  const posts = await generationPosts(page);
  expect(posts.filter((path) => path.endsWith('/authoring/generations'))).toHaveLength(1);
  expect(posts.findIndex((path) => path.endsWith('/authoring/generations'))).toBeGreaterThan(
    estimateAt,
  );
}

async function patchCalls(page: Page) {
  return page.evaluate(
    (key) =>
      (window[key] ?? []).filter(
        (record) =>
          record.method === 'PATCH' &&
          new URL(record.url, location.origin).pathname.includes('/authoring/manual-cases/'),
      ),
    FIXTURE_REQUEST_LOG,
  );
}

/** From the tree root to the case list row, then into the editor. */
async function openCaseFromTree(page: Page, locale: ShellLocale): Promise<void> {
  await page.goto(
    withVariants(localePath(locale, AUTHORING), [
      '?fixture.variant.getManualCase=from-table',
      '?fixture.variant.updateManualCase=from-table',
    ]),
  );
  await page.locator(`[data-scope="${ROOT}"]`).click();
  const row = page.locator(`app-authoring-case-rows a[data-case-view][href*="${CASE_601}"]`);
  await expect(row).toBeVisible();
  await row.click();
  await expect(page).toHaveURL(new RegExp(`/authoring/cases/${CASE_601}`));
  await expect(page.locator('#case-title')).toBeVisible();
}

for (const locale of ['vi', 'en'] as const) {
  test(`${locale}: tree -> case -> editor -> save in one connected walk`, async ({ page }) => {
    await openCaseFromTree(page, locale);
    const title = page.locator('#case-title');
    await expect(title).toHaveValue(/Tuỳ chọn giao hàng/);
    await title.fill(`Connected flow save ${locale}`);
    await page.locator('[data-editor-save]').click();
    await expect(page.locator('[data-editor-saved]')).toBeVisible();
    const writes = await patchCalls(page);
    expect(writes).toHaveLength(1);
    expect(writes[0]?.headers['if-match']).toEqual(['"5"']);
  });
}

async function fillRequirement(page: Page): Promise<void> {
  await page.locator('textarea[name=requirement]').fill('Customers can pay an order by card.');
  await page.locator('app-generation-input-stage [role=combobox]').click();
  await page.getByRole('option').first().click();
}

test('vi: checklist estimate shows cost and balance before any generation POST', async ({
  page,
}) => {
  await page.goto(localePath('vi', GENERATION));
  await fillRequirement(page);
  await page.locator('[data-generation-analyse]').click();
  await expect(page.locator('[data-estimate-cost]')).toHaveText(/\d/);
  await expect(page.locator('[data-estimate-balance]')).toContainText(/\d/);
  expect(await createCalls(page)).toBe(0);
  const estimated = await generationPosts(page);
  const estimateAt = estimated.findIndex((path) =>
    path.endsWith('/authoring/generations/estimate'),
  );
  expect(estimateAt).toBeGreaterThanOrEqual(0);

  await page.locator('[data-generation-generate]').click();
  await expect(page.locator('[data-preflight-dialog] [data-estimate-cost]')).toHaveText(/\d/);
  await expect(page.locator('[data-preflight-dialog] [data-estimate-balance]')).toContainText(/\d/);
  expect(await createCalls(page)).toBe(0);
  await page.locator('[data-preflight-cancel]').click();
  expect(await createCalls(page)).toBe(0);

  await page.locator('[data-generation-generate]').click();
  await expect(page.locator('[data-preflight-dialog]')).toBeVisible();
  expect(await createCalls(page)).toBe(0);
  await page.locator('[data-preflight-confirm]').click();
  await expectEstimateThenSingleCreate(page, estimateAt);
});

test('vi: test cases from applied items shows cost and balance before any generation POST', async ({
  page,
}) => {
  await page.goto(
    withVariants(localePath('vi', GENERATION), [
      '?fixture.variant.estimateAuthoringGeneration=cases-ready',
      '?fixture.variant.createAuthoringGeneration=cases-ready',
    ]),
  );
  await page.locator('[data-stage-tab]').last().click();
  await page.locator('[data-item] [role=checkbox]').first().click();
  await page.locator('[data-request-estimate]').click();
  await expect(page.locator('[data-estimate-cost]')).toHaveText(/\d/);
  await expect(page.locator('[data-estimate-balance]')).toContainText(/\d/);
  expect(await createCalls(page)).toBe(0);
  const estimated = await generationPosts(page);
  const estimateAt = estimated.findIndex((path) =>
    path.endsWith('/authoring/generations/estimate'),
  );
  expect(estimateAt).toBeGreaterThanOrEqual(0);

  await page.locator('[data-generation-generate]').click();
  await expect(page.locator('[data-preflight-dialog] [data-estimate-cost]')).toHaveText(/\d/);
  expect(await createCalls(page)).toBe(0);
  await page.locator('[data-preflight-cancel]').click();
  expect(await createCalls(page)).toBe(0);

  await page.locator('[data-generation-generate]').click();
  await expect(page.locator('[data-preflight-dialog]')).toBeVisible();
  expect(await createCalls(page)).toBe(0);
  await page.locator('[data-preflight-confirm]').click();
  await expectEstimateThenSingleCreate(page, estimateAt);
});

test('vi: a credit refusal blocks the checklist generation call', async ({ page }) => {
  await page.goto(
    withVariants(localePath('vi', GENERATION), [
      '?fixture.variant.estimateAuthoringGeneration=credits-exhausted',
    ]),
  );
  await fillRequirement(page);
  await page.locator('[data-generation-analyse]').click();
  const blocked = page.locator('[data-generation-blocked]');
  await expect(blocked).toBeVisible();
  await expect(blocked).toHaveAttribute('data-kind', 'credits_exhausted');
  await expect(page.locator('[data-generation-generate]')).toHaveCount(0);
  expect(await createCalls(page)).toBe(0);
});

test('en: a credit refusal blocks the test-cases generation call', async ({ page }) => {
  await page.goto(
    withVariants(localePath('en', GENERATION), [
      '?fixture.variant.estimateAuthoringGeneration=credits-exhausted',
    ]),
  );
  await page.locator('[data-stage-tab]').last().click();
  await page.locator('[data-item] [role=checkbox]').first().click();
  await page.locator('[data-request-estimate]').click();
  const blocked = page.locator('[data-generation-blocked]');
  await expect(blocked).toBeVisible();
  await expect(blocked).toHaveAttribute('data-kind', 'credits_exhausted');
  await expect(page.locator('[data-generation-generate]')).toHaveCount(0);
  expect(await createCalls(page)).toBe(0);
});
