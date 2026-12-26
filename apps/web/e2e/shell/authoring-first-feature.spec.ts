// From an empty project to a requirement ready for generation, by name and without a raw id. Every
// step after the first load stays in the app, so the fixture keeps what was made.
import { expect, test } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  withVariants,
} from './support';

const AUTHORING = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring`;

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    test(`first feature, requirement by name, generate action (${locale}, ${theme})`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);
      await page.setViewportSize({ width: 1440, height: 1000 });
      await page.goto(
        withVariants(localePath(locale, AUTHORING), [
          '?fixture.variant.listAuthoringTree=empty&fixture.variant.listManualCases=empty',
        ]),
      );

      await page.locator('[data-authoring-project-empty] button').click();
      await page.locator('#tree-write-name').fill('Tài khoản');
      await page.locator('#tree-write-feature').fill('Đăng nhập');
      await expectNoA11yViolations(page, locale);
      await page.locator('[data-tree-write-submit]').click();
      await expect(page.locator('[data-tree-write-form]')).toHaveCount(0);
      await expect(page.locator('app-authoring-tree-pane [data-scope]').first()).toContainText(
        'Tài khoản',
      );

      await page.locator('a[href$="/authoring/requirements"]').first().click();
      await page.locator('a[href$="/requirements/new"]').first().click();
      await page.locator('#requirement-title').fill('Khách đăng nhập bằng email');
      await page.locator('[data-feature-choose]').click();
      const picker = page.locator('[data-feature-tree]');
      await picker.locator('[data-disclosure]').first().click();
      await expectNoA11yViolations(page, locale);
      await picker.locator('[data-scope]').filter({ hasText: 'Đăng nhập' }).click();
      await expect(page.locator('[data-feature-current]')).toContainText('Tài khoản / Đăng nhập');
      await page.locator('app-requirement-editor button[type="submit"]').click();

      await expect(page.locator('[data-generate]')).toHaveAttribute(
        'href',
        /\/generation\?requirement=[^&]+$/,
      );
    });
  }
}
