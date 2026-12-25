import { expect, test, type Locator, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import type {} from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  authoringTreePath,
  IDS,
  LEAF,
  PAGE,
  readOnlyTreePath,
  ROOT,
  TREE,
} from './authoring-tree.helpers';
import { LOCALES, seedStoredTheme, THEMES, withVariants } from './support';

const ACCOUNT = '018f0000-0000-7000-8000-000000000108';

async function tabTo(page: Page, target: Locator): Promise<void> {
  for (let step = 0; step < 120; step++) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}

for (const locale of LOCALES) {
  const base = readOnlyTreePath(locale);
  const projectRoots = locale === 'vi' ? 'Các nút gốc của dự án' : 'Project roots';

  test(`tree native Tab and arrow model never selects on focus (${locale})`, async ({ page }) => {
    await page.goto(base);
    const root = page.locator(`[data-disclosure="${ROOT}"]`);
    const scope = page.locator(`[data-scope="${ROOT}"]`);
    const account = page.locator(`[data-scope="${ACCOUNT}"]`);
    const hint = page.getByRole('button', {
      name: locale === 'vi' ? 'Gợi ý: Phân cấp dự án' : 'Hint: Project hierarchy',
    });
    const help = page.locator('#authoring-tree-keyboard');
    const keys = locale === 'vi' ? /Phím mũi tên, Home, End/ : /Arrow keys, Home, End/;
    await expect(help).toBeHidden();
    await expect(page.locator('ul.hierarchy')).toHaveAccessibleDescription(keys);
    await tabTo(page, hint);
    await page.keyboard.press('Enter');
    await expect(help).toBeVisible();
    await expect(help).toHaveText(keys);
    await page.keyboard.press('Escape');
    await expect(help).toBeHidden();
    await expect(hint).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(root).toBeFocused();
    await expect(root).toHaveAttribute('aria-expanded', 'false');
    await page.keyboard.press('Tab');
    await expect(scope).toBeFocused();
    expect(new URL(page.url()).searchParams.has('node_id')).toBe(false);
    await root.focus();
    await page.keyboard.press('ArrowRight');
    await expect(root).toHaveAttribute('aria-expanded', 'true');
    await expect(page.locator(`[data-disclosure="${IDS[1]}"]`)).toBeVisible();
    await expect(root).toBeFocused();
    await page.keyboard.press('ArrowRight');
    const child = page.locator(`[data-disclosure="${IDS[1]}"]`);
    await expect(child).toBeFocused();
    await page.keyboard.press('ArrowLeft');
    await expect(root).toBeFocused();
    await page.keyboard.press('ArrowDown');
    await expect(child).toBeFocused();
    await page.keyboard.press('End');
    await expect(account).toBeFocused();
    await page.keyboard.press('Home');
    await expect(root).toBeFocused();
    await page.keyboard.press('t');
    await expect(account).toBeFocused();
    await page.keyboard.press('t');
    await expect(root).toBeFocused();
    await page.keyboard.press('Space');
    await expect(root).toHaveAttribute('aria-expanded', 'false');
    await page.keyboard.press('Enter');
    await expect(root).toHaveAttribute('aria-expanded', 'true');
    await page.keyboard.press('Tab');
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(new RegExp(`node_id=${ROOT}`));
    await expect(scope).toHaveAttribute('aria-current', 'location');
    await expect(page.locator('[role="tree"], [role="treeitem"]')).toHaveCount(0);
  });

  test(`tree restores root-first paths and node URL across reload/back/forward (${locale})`, async ({
    page,
  }) => {
    await page.goto(withVariants(base, [`?node_id=${LEAF}&cursor=old-case-cursor`]));
    const crumbs = page.locator('[data-authoring-breadcrumb] li');
    await expect(crumbs).toHaveCount(8);
    await expect(crumbs.first()).toHaveText(projectRoots);
    await expect(crumbs.nth(1)).toContainText('Thanh toán');
    await expect(crumbs.last()).toContainText('Tổng kết kiểm thử');
    await expect(page.locator(`[data-disclosure="${ROOT}"]`)).toHaveAttribute(
      'aria-expanded',
      'false',
    );
    await expect(page.locator(`[data-node-id="${LEAF}"]`)).toHaveCount(0);
    await crumbs.nth(1).getByRole('button').click();
    await expect(page).toHaveURL(new RegExp(`node_id=${ROOT}`));
    expect(new URL(page.url()).searchParams.has('cursor')).toBe(false);
    await expect(crumbs).toHaveCount(2);
    await page.goBack();
    await expect(page).toHaveURL(new RegExp(`node_id=${LEAF}`));
    await expect(crumbs).toHaveCount(8);
    await page.goForward();
    await expect(crumbs).toHaveCount(2);
    await page.reload();
    await expect(crumbs).toHaveCount(2);
    await expect(crumbs.last()).toContainText('Thanh toán');
    await crumbs.first().getByRole('button').click();
    await expect(crumbs).toHaveCount(1);
    expect(new URL(page.url()).searchParams.has('node_id')).toBe(false);
  });

  test(`tree returns focus before collapsing a focused descendant (${locale})`, async ({
    page,
  }) => {
    await page.goto(base);
    const root = page.locator(`[data-disclosure="${ROOT}"]`);
    await root.click();
    const child = page.locator(`[data-disclosure="${IDS[1]}"]`);
    await child.focus();
    // A dispatched activation does not move focus first, unlike a pointer click.
    await root.dispatchEvent('click');
    await expect(root).toBeFocused();
    await expect(root).toHaveAttribute('aria-expanded', 'false');
    await expect(child).toHaveCount(0);
  });

  test(`empty project offers import without table controls (${locale})`, async ({ page }) => {
    await page.goto(
      withVariants(base, [
        '?fixture.variant.listAuthoringTree=empty&fixture.variant.listManualCases=empty',
      ]),
    );
    const blank = page.locator('[data-authoring-project-empty]');
    await expect(blank).toBeVisible();
    await expect(page.locator(PAGE + ' app-empty-pattern')).toHaveCount(1);
    await expect(page.locator('[data-case-filters], #authoring-case-page-size')).toHaveCount(0);
    await blank.getByRole('button').click();
    await expect(page).toHaveURL(/\/authoring\/import-export(?:[?#]|$)/);
  });

  test(`tree loading, empty, unavailable, denied and missing states leave the case region alone (${locale})`, async ({
    page,
  }) => {
    await page.goto(withVariants(base, ['?fixture.variant.listAuthoringTree=loading']));
    await expect(page.locator(`${PAGE} app-loading-pattern`).first()).toBeVisible();
    await expect(page.locator('[data-authoring-cases]')).toBeVisible();
    await expect(page.locator(`${TREE} [data-node-id]`)).toHaveCount(2);
    for (const [variant, selector] of [
      ['empty', 'app-empty-pattern'],
      ['error', 'app-error-pattern'],
      ['forbidden', 'app-forbidden-pattern'],
      ['not-found', 'app-not-found-pattern'],
      ['rate-limited', 'app-retry-after'],
    ]) {
      const selected = variant === 'forbidden' || variant === 'not-found' ? `&node_id=${LEAF}` : '';
      await page.goto(
        withVariants(base, [`?fixture.variant.listAuthoringTree=${variant}${selected}`]),
      );
      await expect(page.locator(`${PAGE} ${selector}`)).toBeVisible();
      await expect(page.locator('[data-authoring-cases]')).toBeVisible();
      await expect(page.locator(`${TREE} [data-node-id]`)).toHaveCount(0);
      if (variant === 'forbidden' || variant === 'not-found') {
        await expect(page.locator(PAGE)).not.toContainText(LEAF);
        await expect(page.locator('[data-authoring-breadcrumb]')).toHaveCount(0);
      }
      await expectNoA11yViolations(page, PAGE);
    }
  });

  test(`tree stale refresh preserves usable roots and provides explicit retry (${locale})`, async ({
    page,
  }) => {
    await page.goto(withVariants(base, ['?fixture.variant.listAuthoringTree=stale']));
    await expect(page.locator(`${TREE} [data-node-id]`)).toHaveCount(2);
    await page.locator('[data-authoring-refresh]').click();
    await expect(page.locator('[data-authoring-stale]')).toBeVisible();
    await expect(page.locator(`${PAGE} app-error-pattern`)).toBeVisible();
    await expect(page.locator(`${TREE} [data-node-id]`)).toHaveCount(2);
    await page.locator(`${PAGE} app-error-pattern button`).click();
    await expect(page.locator('[data-authoring-stale]')).toBeVisible();
    await expect(page.locator('[data-authoring-cases]')).toBeVisible();
    await expectNoA11yViolations(page, PAGE);
  });

  test(`child loading, empty and retryable error stay inside the expanded branch (${locale})`, async ({
    page,
  }) => {
    for (const [variant, selector] of [
      ['slow-children', 'app-loading-pattern'],
      ['child-empty', 'app-empty-pattern'],
      ['child-error', 'app-error-pattern'],
    ]) {
      await page.goto(withVariants(base, [`?fixture.variant.listAuthoringTree=${variant}`]));
      await page.locator(`[data-disclosure="${ROOT}"]`).click();
      await expect(page.locator(`${TREE} ${selector}`)).toBeVisible();
      await expect(page.locator(`[data-scope="${ACCOUNT}"]`)).toBeEnabled();
      await expect(page.locator('[data-authoring-cases]')).toBeVisible();
      if (variant === 'child-error') {
        await page.locator(`${TREE} app-error-pattern button`).click();
        await expect(page.locator(`${TREE} app-error-pattern`)).toBeVisible();
      }
    }
  });
}

const CASE_TABLE = 'app-authoring-case-table';
const CASE_ROWS = 'app-authoring-case-rows';
const CHECKLIST = '018f0000-0000-7000-8000-000000000201';

async function lastCaseQuery(page: Page): Promise<Record<string, string>> {
  return page.evaluate(() => {
    const request = window.__evidgateFixtureRequests
      ?.filter((entry) => entry.url.includes('/authoring/manual-cases'))
      .at(-1);
    return request ? Object.fromEntries(new URL(request.url, location.origin).searchParams) : {};
  });
}

for (const locale of LOCALES) {
  const base = readOnlyTreePath(locale);

  test(`filter guidance remains accessible at 390px (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(base);
    const hint = page.getByRole('button', {
      name: locale === 'vi' ? 'Gợi ý: Độ bao phủ' : 'Hint: Coverage',
    });
    const help = page.locator('#authoring-case-scope-help');
    const text = locale === 'vi' ? /Bộ lọc tìm trong danh sách/ : /Filters search the server list/;
    const coverage = page.locator('#authoring-case-covered');
    await expect(help).toBeHidden();
    await expect(page.locator('form.filters')).toHaveAccessibleDescription(text);
    await expect(coverage).toHaveAccessibleDescription(text);
    await page.locator('#authoring-case-source').focus();
    await page.keyboard.press('Tab');
    await expect(hint).toBeFocused();
    await page.keyboard.press('Space');
    await expect(help).toBeInViewport();
    await expect(help).toHaveText(text);
    await page.keyboard.press('Escape');
    await expect(help).toBeHidden();
    await expect(hint).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(coverage).toBeFocused();
  });

  test(`case table sends every supported filter and restores URL history (${locale})`, async ({
    page,
  }) => {
    await page.goto(
      withVariants(base, [
        `?node_id=${ROOT}&item_id=${CHECKLIST}&state=draft&priority=high&covered=true&q=${encodeURIComponent('địa')}&limit=100`,
      ]),
    );
    await expect(page.locator(`${CASE_ROWS} [data-row-id]`)).toHaveCount(1);
    expect(await lastCaseQuery(page)).toEqual({
      node_id: ROOT,
      item_id: CHECKLIST,
      state: 'draft',
      priority: 'high',
      covered: 'true',
      q: 'địa',
      limit: '100',
    });
    const search = page.locator('#authoring-case-search');
    await search.fill('no matching case');
    await page.locator('[data-case-apply]').click();
    await expect(page.locator(`${CASE_TABLE} app-empty-pattern`)).toBeVisible();
    expect(new URL(page.url()).searchParams.has('cursor')).toBe(false);
    await page.goBack();
    await expect(search).toHaveValue('địa');
    await expect(page.locator(`${CASE_ROWS} [data-row-id]`)).toHaveCount(1);
    await page.goForward();
    await expect(search).toHaveValue('no matching case');
    await expect(page.locator(`${CASE_TABLE} app-empty-pattern`)).toBeVisible();
    await page.locator(`${CASE_TABLE} app-empty-pattern button`).click();
    await expect(search).toHaveValue('');
    expect(new URL(page.url()).searchParams.get('node_id')).toBe(ROOT);
    await expect(page.locator(`${CASE_ROWS} [data-row-id]`)).toHaveCount(2);
  });

  test(`case table mixes visible selection, resets it for filters, and refuses unsupported scope (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto(base);
    const all = page.locator('[data-select-visible] [role="checkbox"]');
    const rowBoxes = page.locator('[data-case-select] [role="checkbox"]');
    await expect(rowBoxes).toHaveCount(2);
    await tabTo(page, all);
    await page.keyboard.press('Space');
    await expect(all).toHaveAttribute('aria-checked', 'true');
    await rowBoxes.first().click();
    await expect(all).toHaveAttribute('aria-checked', 'mixed');
    await expect(page.locator('[data-selection-summary]')).toContainText(/1.*2/);
    const exportAction = page.locator('button[data-export-selection]');
    await expect(exportAction).toHaveAttribute('aria-disabled', 'true');
    await expect(exportAction).toHaveAccessibleDescription(
      locale === 'vi' ? /Chưa thể xuất lựa chọn/ : /Selection export is unavailable/,
    );
    await expect(page.locator('#authoring-export-help')).toBeHidden();
    const url = page.url();
    const requestCount = () => window.__evidgateFixtureRequests?.length;
    const before = await page.evaluate(requestCount);
    expect(before).toBeGreaterThan(0);
    await exportAction.focus();
    await expect(exportAction).toBeFocused();
    await page.keyboard.press('Enter');
    await page.keyboard.press('Space');
    await exportAction.dispatchEvent('click');
    await expect(page).toHaveURL(url);
    expect(await page.evaluate(requestCount)).toBe(before);
    await page.locator('button[aria-controls="authoring-export-help"]').click();
    await expect(page.locator('#authoring-export-help')).toBeVisible();
    await page.locator('[data-case-filter-help] summary').click();
    await expect(page.locator('#authoring-case-source')).toBeEnabled();
    await expect(page.locator('#authoring-case-owner')).toBeEnabled();
    await page.locator('#authoring-case-search').fill('Áp dụng');
    await page.locator('[data-case-apply]').click();
    await expect(rowBoxes).toHaveCount(1);
    await expect(all).toHaveAttribute('aria-checked', 'false');
    expect(await lastCaseQuery(page)).not.toHaveProperty('source');
    expect(await lastCaseQuery(page)).not.toHaveProperty('owner');
    await expectNoA11yViolations(page, PAGE);
  });

  test(`case source and creator filters survive reload and browser back (${locale})`, async ({
    page,
  }) => {
    await page.goto(base);
    const source = page.locator('#authoring-case-source');
    const creator = page.locator('#authoring-case-owner');
    const rows = page.locator(`${CASE_ROWS} [data-row-id]`);
    await expect(rows).toHaveCount(2);
    await page.locator('[data-case-filter-help] summary').click();
    const pick = async (trigger: Locator, index: number) => {
      await trigger.click();
      const option = page.getByRole('option').nth(index);
      const label = await option.innerText();
      await option.click();
      await expect(trigger).toHaveText(label);
      return label;
    };
    const chosen = [await pick(source, 3), await pick(creator, 1)];
    await page.locator('[data-case-apply]').click();
    const expectRestored = async () => {
      await expect(rows).toHaveCount(1);
      await expect(page.locator(CASE_ROWS)).toContainText('SHOP-603');
      await expect(source).toHaveText(chosen[0]!);
      await expect(creator).toHaveText(chosen[1]!);
      const url = new URL(page.url()).searchParams;
      expect([url.get('source'), url.get('owner')]).toEqual(['import', 'me']);
      expect(await lastCaseQuery(page)).toMatchObject({ source: 'import', owner: 'me' });
    };
    await expectRestored();
    await page.reload();
    await expectRestored();
    await pick(source, 0);
    await pick(creator, 0);
    await page.locator('[data-case-apply]').click();
    await expect(rows).toHaveCount(2);
    expect(new URL(page.url()).search).not.toMatch(/[?&](source|owner)=/);
    await page.goBack();
    await expectRestored();
  });

  test(`case table pages opaquely and resets cursor and selection on filtering (${locale})`, async ({
    page,
  }) => {
    await page.goto(base);
    await expect(page.locator(`${CASE_ROWS} [data-row-id]`)).toHaveCount(2);
    await page.locator(`${CASE_TABLE} app-data-table-pager [data-page="next"]`).click();
    await expect(page.locator(`${CASE_ROWS} [data-row-id]`)).toHaveCount(1);
    await expect(page).toHaveURL(/cursor=authoring-cases-2/);
    expect((await lastCaseQuery(page))['cursor']).toBe('authoring-cases-2');
    await page.locator('#authoring-case-search').fill('Địa chỉ');
    await page.locator('[data-case-apply]').click();
    await expect(page.locator(`${CASE_ROWS} [data-row-id]`)).toHaveCount(2);
    expect(new URL(page.url()).searchParams.has('cursor')).toBe(false);
    expect(await lastCaseQuery(page)).not.toHaveProperty('cursor');
  });

  test(`case table independently renders loading, empty, forbidden and Retry-After (${locale})`, async ({
    page,
  }) => {
    for (const [variant, selector] of [
      ['loading', 'app-loading-pattern'],
      ['empty', 'app-empty-pattern'],
      ['error', 'app-error-pattern'],
      ['forbidden', 'app-forbidden-pattern'],
      ['unavailable', 'app-retry-after'],
    ]) {
      await page.goto(withVariants(base, [`?fixture.variant.listManualCases=${variant}`]));
      await expect(page.locator(`${CASE_TABLE} ${selector}`)).toBeVisible();
      await expect(page.locator(`${TREE} [data-node-id]`)).toHaveCount(2);
      if (variant === 'forbidden')
        await expect(page.locator(CASE_TABLE)).not.toContainText('SHOP-601');
      if (variant === 'unavailable')
        await expect(page.locator(`${CASE_TABLE} app-retry-after button`)).toBeDisabled();
    }
  });

  for (const theme of THEMES)
    for (const width of [360, 900, 1280, 1440]) {
      test(`case table long titles reflow with keyboard inspection and axe (${locale}, ${theme}, ${width})`, async ({
        page,
      }) => {
        await seedStoredTheme(page, theme);
        await page.setViewportSize({ width, height: 900 });
        await page.goto(base);
        await expect(page.locator(CASE_ROWS)).toContainText('Tuỳ chọn giao hàng');
        const fieldGrid = page.locator('[data-case-filters] .filter-fields');
        const gridLayout = await fieldGrid.evaluate((grid) => {
          const pane = grid.closest('app-authoring-case-table');
          if (!pane) throw new Error('Missing case pane');
          return {
            widthInEm: pane.clientWidth / parseFloat(getComputedStyle(pane).fontSize),
            columns: getComputedStyle(grid).gridTemplateColumns.split(' ').length,
          };
        });
        expect(gridLayout.columns).toBe(
          gridLayout.widthInEm >= 52 ? 5 : gridLayout.widthInEm >= 32 ? 3 : 1,
        );
        const widths = await fieldGrid
          .locator('input, button[role="combobox"]')
          .evaluateAll((fields) => fields.map((field) => field.getBoundingClientRect().width));
        expect(widths).toHaveLength(7);
        expect(Math.max(...widths) - Math.min(...widths)).toBeLessThanOrEqual(1);
        const identifiers = page.locator(`${CASE_ROWS} [data-case-identifiers]`).first();
        await identifiers.click();
        const dialog = page.getByRole('dialog');
        await expect(dialog).toHaveAccessibleName(/SHOP-601/);
        await expect(dialog).toContainText('018f0000-0000-7000-8000-000000000777');
        const versionTerm = dialog.getByRole('term').filter({
          hasText: locale === 'vi' ? 'Phiên bản ca kiểm thử' : 'Case version',
        });
        const versionValue = versionTerm.locator('+ dd');
        await expect(versionValue).toHaveText('r5');
        expect(
          await versionValue.evaluate(
            (value) =>
              value.getBoundingClientRect().top -
              value.previousElementSibling!.getBoundingClientRect().bottom,
          ),
        ).toBeGreaterThan(0);
        await page.keyboard.press('Escape');
        await expect(dialog).toHaveCount(0);
        await expect(identifiers).toBeFocused();
        if (width === 1440) {
          await expect(page.locator(`${CASE_ROWS} [data-row-id]`).first()).toBeInViewport();
        }
        if (width === 900) {
          const treeScroll = page.locator('[aria-labelledby="authoring-hierarchy-title"]');
          expect(await treeScroll.evaluate((el) => el.scrollHeight > el.clientHeight)).toBe(true);
        }
        await expect(page.locator('[data-case-refresh]')).toHaveAccessibleName(
          locale === 'vi' ? 'Làm mới ca kiểm thử' : 'Refresh cases',
        );
        if (width < 768) {
          await expect(page.locator('[data-case-select]')).toHaveCount(0);
          await expect(page.locator('[data-selection-notice]')).toBeVisible();
          await expect(page.locator(`${CASE_ROWS} dl`)).not.toHaveCount(0);
        }
        await page.locator('#authoring-case-search').focus();
        await page.keyboard.press('Tab');
        await expect(page.locator('[data-case-apply]')).toBeFocused();
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
          true,
        );
        await expectNoA11yViolations(page, PAGE);
      });
    }
}

test('case table keeps a bounded visible page while browsing more than 200 cases', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1920, height: 1080 });
  const base = authoringTreePath('en');
  await page.goto(withVariants(base, ['?fixture.variant.listManualCases=bulk&limit=100']));
  const pager = page.locator(`${CASE_TABLE} app-data-table-pager`);
  const rows = page.locator(`${CASE_ROWS} [data-row-id]`);
  await expect(rows).toHaveCount(100);
  await expect(pager.locator('[role="status"]')).toHaveText('Page 1');
  await pager.locator('[data-page="next"]').click();
  await expect(pager.locator('[role="status"]')).toHaveText('Page 2');
  await expect(rows).toHaveCount(100);
  await pager.locator('[data-page="next"]').click();
  await expect(pager.locator('[role="status"]')).toHaveText('Page 3');
  await expect(rows).toHaveCount(5);
  await expect(pager.locator('[data-page="next"]')).toHaveAttribute('aria-disabled', 'true');
  await pager.locator('[data-page="previous"]').click();
  await expect(pager.locator('[role="status"]')).toHaveText('Page 2');
  await expect(rows).toHaveCount(100);
  await expect(page.locator(`${CASE_ROWS} cdk-virtual-scroll-viewport`)).toHaveCount(0);
});
