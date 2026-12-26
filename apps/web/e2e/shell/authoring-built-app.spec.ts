// The built fixtures bundle on the authoring screens for the checks the screen specs cannot make
// without a real bundle: hostile text on tree and editor, and a reader whose grant set lacks
// authoring writes.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { FIXTURE_REQUEST_LOG } from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  LIMITED_GRANTS,
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

const AUTHORING = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring`;
const GENERATION = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/generation`;
const PENDING = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/pending-changes`;
const EDITOR_CASE = 'a4430000-0000-4000-8000-000000000001';
const HOSTILE_CASE = '018f0000-0000-7000-8000-0000b7426003';
const HOSTILE_ROOT = '018f0000-0000-7000-8000-000000000102';

async function writes(page: Page) {
  return page.evaluate(
    (key) =>
      (window[key] ?? []).filter((record) => !['GET', 'HEAD', 'OPTIONS'].includes(record.method)),
    FIXTURE_REQUEST_LOG,
  );
}

test('vi: hostile HTML, script and RTL-override text stay text on the tree', async ({ page }) => {
  const dialogs: string[] = [];
  page.on('dialog', (dialog) => {
    dialogs.push(dialog.message());
    void dialog.dismiss();
  });
  await page.goto(
    withVariants(localePath('vi', AUTHORING), ['?fixture.variant.listAuthoringTree=hostile-text']),
  );
  const root = page.locator(`[data-scope="${HOSTILE_ROOT}"]`);
  await expect(root).toBeVisible();
  await expect(root).toContainText('<img src=x onerror=alert(1)>');
  await expect(page.locator('[data-scope="018f0000-0000-7000-8000-0000b7429002"]')).toContainText(
    '\u202ejavascript:alert(1)',
  );
  await expect(
    page.locator('#main-content').locator('img, script, iframe, a[href^="javascript:" i]'),
  ).toHaveCount(0);
  await expectNoA11yViolations(page, 'vi hostile tree');
  expect(dialogs).toEqual([]);
});

test('vi: hostile HTML, script and RTL-override text stay text in the editor', async ({ page }) => {
  const dialogs: string[] = [];
  page.on('dialog', (dialog) => {
    dialogs.push(dialog.message());
    void dialog.dismiss();
  });
  await page.goto(
    withVariants(localePath('vi', `${AUTHORING}/cases/${HOSTILE_CASE}`), [
      '?fixture.variant.getManualCase=hostile-text',
    ]),
  );
  const title = page.locator('#case-title');
  await expect(title).toBeVisible();
  await expect(title).toHaveValue(/<img src=x onerror=alert\(1\)> \u202eevil/);
  await expect(page.locator('#case-description')).toHaveValue(/javascript:alert\(1\)/);
  await expect(
    page.locator('#main-content').locator('img, script, iframe, a[href^="javascript:" i]'),
  ).toHaveCount(0);
  await expectNoA11yViolations(page, 'vi hostile editor');
  expect(dialogs).toEqual([]);
});

for (const locale of ['vi'] as const satisfies readonly ShellLocale[]) {
  test(`${locale}: a reader without authoring write or generate sees explained disabled actions and sends no write`, async ({
    page,
  }) => {
    await page.goto(withVariants(localePath(locale, AUTHORING), [LIMITED_GRANTS]));
    await expect(page.locator(`[data-scope="018f0000-0000-7000-8000-000000000101"]`)).toBeVisible();
    await expect(page.locator('[data-authoring-generate]')).toHaveCount(0);
    expect(await writes(page)).toEqual([]);

    await page.goto(withVariants(localePath(locale, GENERATION), [LIMITED_GRANTS]));
    await expect(page.locator('[data-generation-denied]')).toBeVisible();
    await expect(page.locator('textarea[name=requirement]')).toHaveAttribute('readonly', '');
    await expect(page.locator('[data-generation-analyse]')).toHaveCount(0);
    expect(await writes(page)).toEqual([]);

    await page.goto(
      withVariants(localePath(locale, `${AUTHORING}/cases/${EDITOR_CASE}`), [LIMITED_GRANTS]),
    );
    await expect(page.locator('#case-title')).toBeVisible();
    await expect(page.locator('[data-editor-save]')).toBeDisabled();
    await expect(page.locator('#case-write-reason')).toContainText(
      'cần quyền soạn nội dung kiểm thử',
    );
    expect(await writes(page)).toEqual([]);

    await page.goto(withVariants(localePath(locale, PENDING), [LIMITED_GRANTS]));
    await expect(page.locator('app-forbidden-pattern')).toBeVisible();
    await expect(page).toHaveURL(new RegExp(`/${locale}/forbidden$`));
    expect(await writes(page)).toEqual([]);
  });
}
