import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  withVariants,
  type ShellLocale,
} from './support';

const CATALOG = `/dev/catalog-list/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;
const IDENTITIES = '[data-testid="mapping-identity"]';
const ID = (n: number) => `018f0000-0000-7000-8000-0000000ab00${n}`;

function mappings(locale: ShellLocale, ...queries: string[]): string {
  return withVariants(localePath(locale, `${CATALOG}/mappings`), queries);
}

async function openRow(page: Page, id: string): Promise<void> {
  await page.locator(`[data-row-id="${id}"]`).locator('[data-testid="mapping-open"]').click();
  await expect(page.getByRole('dialog')).toBeVisible();
}

async function hasNoHorizontalScroll(page: Page): Promise<void> {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
}

for (const locale of LOCALES) {
  test(`catalog links to the queue and the state filter lives in the address (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(localePath(locale, CATALOG));
    await page.locator('[data-testid="catalog-mappings-link"]').click();
    await expect(page).toHaveURL(/\/mappings$/);
    await expect(page.locator(IDENTITIES)).toHaveCount(3);

    await page.locator('#mapping-state').click();
    await page.getByRole('option', { name: locale === 'vi' ? 'Xung đột' : 'Conflicted' }).click();
    await expect(page).toHaveURL(/state=conflicted/);
    await expect(page.locator(IDENTITIES)).toHaveCount(1);
    await page.goBack();
    await expect(page.locator(IDENTITIES)).toHaveCount(3);
  });

  for (const theme of THEMES)
    test(`queue and resolve dialog pass axe (${locale}, ${theme})`, async ({ page }) => {
      await seedStoredTheme(page, theme);
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(mappings(locale));
      await expect(page.locator(IDENTITIES)).toHaveCount(3);
      await expectNoA11yViolations(page, 'mapping resolution');

      await openRow(page, ID(1));
      await expect(page.locator('[data-testid="case-picker-option"]')).toHaveCount(2);
      // The bind button fades from its disabled colours once the proposal is selected.
      await expect(page.locator('[data-testid="mapping-bind"]')).toBeEnabled();
      await page.waitForFunction(() =>
        document.getAnimations().every((animation) => !(animation instanceof CSSTransition)),
      );
      await expectNoA11yViolations(page, 'mapping resolution');
    });
}

test('a linked row is marked, and a link to a row not on the page says so', async ({ page }) => {
  await page.goto(mappings('en', `?id=${ID(2)}`));
  await expect(page.locator('[data-mapping-highlight]')).toHaveAttribute('data-mapping-id', ID(2));
  await expect(page.locator('[data-testid="mapping-highlight-missing"]')).toHaveCount(0);

  await page.goto(mappings('en', `?id=${ID(6)}`));
  await expect(page.locator('[data-testid="mapping-highlight-missing"]')).toBeVisible();
});

test('binding the suggested case takes the row out of the queue', async ({ page }) => {
  await page.goto(mappings('en'));
  // The proposal of this row sits on the second page of cases, so it is read by id.
  await openRow(page, ID(3));
  await expect(page.locator('[data-testid="mapping-selected"]')).toContainText(
    'Invoice export totals',
  );
  await page.locator('[data-testid="mapping-bind"]').click();

  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.locator('[data-testid="mapping-notice"]')).toBeFocused();
  await expect(page.locator(IDENTITIES)).toHaveCount(2);
});

test('the case filter covers loaded cases and says how many', async ({ page }) => {
  await page.goto(mappings('en'));
  await openRow(page, ID(2));
  const count = page.locator('[data-testid="case-picker-count"]');
  await expect(count).toContainText('2 loaded cases');
  await page.locator('[data-testid="case-picker-filter"]').fill('invoice');
  await expect(page.locator('[data-testid="case-picker-empty"]')).toContainText('Load more');
  await page.locator('[data-testid="case-picker-more"]').click();
  await expect(count).toContainText('all 3 cases');
  await expect(page.locator('[data-testid="case-picker-option"]')).toHaveCount(1);
  await expect(page.locator('[data-testid="mapping-bind"]')).toBeDisabled();
});

test('dismiss asks once more, and Escape steps back before closing', async ({ page }) => {
  await page.goto(mappings('en'));
  await openRow(page, ID(2));
  await page.locator('[data-testid="mapping-dismiss"]').click();
  await expect(page.locator('[data-testid="mapping-keep"]')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page.locator('[data-testid="mapping-dismiss"]')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.locator(`[data-row-id="${ID(2)}"] [data-testid="mapping-open"]`)).toBeFocused();

  await openRow(page, ID(2));
  await page.locator('[data-testid="mapping-dismiss"]').click();
  await page.locator('[data-testid="mapping-dismiss-confirm"]').click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.locator(IDENTITIES)).toHaveCount(2);
});

test('a conflict is explained and the row is read again', async ({ page }) => {
  await page.goto(mappings('en', '?fixture.variant.resolveCaseImportMapping=conflict'));
  await openRow(page, ID(1));
  await page.locator('[data-testid="mapping-bind"]').click();

  await expect(page.locator('[data-testid="mapping-refusal"]')).toBeFocused();
  await expect(page.locator('[data-testid="mapping-refusal"]')).toContainText('already decided');
  await expect(page.locator('[data-testid="mapping-stale"]')).toBeVisible();
  await expect(page.locator('[data-testid="mapping-bind"]')).toBeDisabled();
  await page.locator('[data-testid="mapping-close"]').click();
  await expect(page.locator(IDENTITIES)).toHaveCount(2);
});

test('a case that left the catalog is refused and another can be chosen', async ({ page }) => {
  await page.goto(mappings('vi', '?fixture.variant.resolveCaseImportMapping=case-not-found'));
  await openRow(page, ID(1));
  await page.locator('[data-testid="mapping-bind"]').click();
  await expect(page.locator('[data-testid="mapping-refusal"]')).toBeVisible();
  await expect(page.locator('[data-testid="case-picker-option"]')).not.toHaveCount(0);
});

test('without case:write the decision controls stay disabled with a reason', async ({ page }) => {
  await page.goto(mappings('en', '?fixture.variant.listPermissions=settings-policy-readonly'));
  await openRow(page, ID(1));
  await expect(page.locator('[data-testid="mapping-reason"]')).toContainText('case:write');
  await expect(page.locator('[data-testid="mapping-bind"]')).toBeDisabled();
  await expect(page.locator('[data-testid="mapping-dismiss"]')).toBeDisabled();
});

test('decided rows are history: a bound one is read only, a dismissed one can be bound', async ({
  page,
}) => {
  await page.goto(mappings('en', '?state=mapped'));
  await expect(page.locator(IDENTITIES)).toHaveCount(2);
  await openRow(page, ID(5));
  await expect(page.locator('[data-testid="mapping-decided"]')).toBeVisible();
  await expect(page.locator('[data-testid="mapping-bind"]')).toHaveCount(0);
  await page.locator('[data-testid="mapping-close"]').click();
  await openRow(page, ID(6));
  await expect(page.locator('[data-testid="mapping-bind"]')).toBeVisible();
  await expect(page.locator('[data-testid="mapping-dismiss"]')).toHaveCount(0);
});

test('empty, failed and next-page reads each have their own state', async ({ page }) => {
  await page.goto(mappings('en', '?fixture.variant.listCaseImportMappings=empty'));
  await expect(page.locator('app-empty-pattern')).toContainText('No unmapped identities');

  await page.goto(mappings('en', '?fixture.variant.listCaseImportMappings=unavailable'));
  await expect(page.locator('app-error-pattern button')).toBeVisible();

  await page.goto(mappings('en', '?fixture.variant.listCaseImportMappings=forbidden'));
  await expect(page.locator('app-forbidden-pattern')).toBeVisible();

  await page.goto(mappings('en', '?fixture.variant.listCaseImportMappings=paged'));
  await expect(page.locator(IDENTITIES)).toHaveCount(2);
  await page.locator('app-data-table-pager [data-page="next"]').click();
  await expect(page.locator(IDENTITIES)).toHaveCount(1);
  await page.locator('app-data-table-pager [data-page="previous"]').click();
  await expect(page.locator(IDENTITIES)).toHaveCount(2);
});

for (const width of [390, 1440])
  test(`untrusted markup and 512-character names stay text and fit at ${width}`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(mappings('vi', '?fixture.variant.listCaseImportMappings=long-names'));
    await expect(page.locator(IDENTITIES)).toHaveCount(2);
    await expect(page.locator(IDENTITIES).first()).toContainText('<img src=x onerror=alert(1)>');
    await expect(page.locator('app-case-mapping-table img')).toHaveCount(0);
    await hasNoHorizontalScroll(page);
    await openRow(page, ID(8));
    await hasNoHorizontalScroll(page);
  });

for (const width of [390, 1440])
  test(`paging keeps focus in the pager at ${width}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    await page.goto(mappings('en', '?fixture.variant.listCaseImportMappings=paged'));
    await expect(page.locator(IDENTITIES)).toHaveCount(2);
    await page.locator('app-data-table-pager [data-page="next"]').click();
    await expect(page.locator(IDENTITIES)).toHaveCount(1);
    await expect(page.locator('app-data-table-pager :focus')).toHaveCount(1);
  });

test('"Load more cases" keeps the keyboard in the picker', async ({ page }) => {
  await page.goto(mappings('en'));
  await page.locator('[data-testid="mapping-open"]').first().click();
  await page.locator('[data-testid="case-picker-more"]').focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-testid="case-picker-more"][aria-busy="true"]')).toHaveCount(0);
  await expect(page.locator('app-case-picker :focus')).toHaveCount(1);
});

test('at 390 each record ends with its action', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(mappings('en'));
  const action = await page.locator('[data-testid="mapping-open"]').first().boundingBox();
  const producer = await page.getByText('playwright', { exact: true }).first().boundingBox();
  expect(action!.y).toBeGreaterThan(producer!.y);
});

test('at 390 the queue is read only and does not scroll sideways', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(mappings('vi'));
  await expect(page.locator(IDENTITIES)).toHaveCount(3);
  await hasNoHorizontalScroll(page);
  await openRow(page, ID(1));
  await expect(page.locator('[data-testid="mapping-bind"]')).toHaveCount(0);
  await expect(page.locator('[data-testid="mapping-dismiss"]')).toHaveCount(0);
  await expect(page.getByRole('dialog').locator('app-desktop-required-notice')).toBeVisible();
  await expectNoA11yViolations(page, 'mapping resolution');
});
