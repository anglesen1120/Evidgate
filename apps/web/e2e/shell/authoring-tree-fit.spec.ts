import { expect, type Page, test } from '@playwright/test';
import { authoringTreePath, LEAF, ROOT, TREE } from './authoring-tree.helpers';
import { LOCALES, withVariants } from './support';

const ROWS = 'app-authoring-case-rows';
const METRIC_CELLS = '[data-authoring-metrics] > div';

/** Every state the screen can show from a plain read, with the element that proves it settled. */
const STATES = [
  ['filled', `?node_id=${ROOT}`, `${TREE} [data-node-id]`],
  ['deep', `?node_id=${LEAF}`, '[data-authoring-breadcrumb] [data-node-details]'],
  [
    'empty',
    '?fixture.variant.listAuthoringTree=empty&fixture.variant.listManualCases=empty',
    '[data-authoring-project-empty]',
  ],
  ['no-match', '?q=zzzz', 'app-authoring-case-table app-empty-pattern'],
  [
    'tree-error',
    '?fixture.variant.listAuthoringTree=error',
    'app-authoring-page app-error-pattern',
  ],
  [
    'rate-limited',
    '?fixture.variant.listAuthoringTree=rate-limited',
    'app-authoring-page app-retry-after',
  ],
  ['denied', '?fixture.variant.listAuthoringTree=forbidden', '[data-authoring-withheld]'],
  ['missing', '?fixture.variant.listAuthoringTree=not-found', '[data-authoring-withheld]'],
  [
    'table-error',
    '?fixture.variant.listManualCases=error',
    'app-authoring-case-table app-error-pattern',
  ],
] as const;

async function expectNoSidewaysScroll(page: Page, label: string): Promise<void> {
  expect(
    await page.evaluate(() => {
      const root = document.documentElement;
      return root.scrollWidth - root.clientWidth;
    }),
    label,
  ).toBeLessThanOrEqual(0);
}

for (const locale of LOCALES) {
  for (const width of [1440, 900, 768, 390]) {
    test(`no state scrolls the document sideways (${locale}, ${width})`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      for (const [state, query, ready] of STATES) {
        await page.goto(withVariants(authoringTreePath(locale), [query]));
        await expect(page.locator(ready).first(), state).toBeVisible();
        await expectNoSidewaysScroll(page, state);
      }
    });
  }

  for (const width of [1440, 390]) {
    test(`counts join one strip with an icon per cell (${locale}, ${width})`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(withVariants(authoringTreePath(locale), [`?node_id=${ROOT}`]));
      const cells = page.locator(METRIC_CELLS);
      await expect(cells).toHaveCount(2);
      await expect(cells.locator('dt app-shell-icon svg')).toHaveCount(2);
      const [first, second] = await cells.evaluateAll((elements) =>
        elements.map((element) => element.getBoundingClientRect().toJSON() as DOMRect),
      );
      if (!first || !second) throw new Error('Missing count cells.');
      expect(Math.abs(first.top - second.top)).toBeLessThanOrEqual(1);
      expect(Math.abs(first.width - second.width)).toBeLessThanOrEqual(1);
      expect(second.left - first.right).toBeGreaterThan(0);
      expect(second.left - first.right).toBeLessThanOrEqual(1.5);
    });

    test(`filter controls are compact on desktop and touch sized when narrow (${locale}, ${width})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(authoringTreePath(locale));
      await expect(page.locator(`${ROWS} [data-case-key]`).first()).toBeVisible();
      const heights = await page
        .locator('[data-case-filters] .filter-fields')
        .locator('input, button[role="combobox"]')
        .evaluateAll((controls) =>
          controls.map((control) => control.getBoundingClientRect().height),
        );
      expect(heights).toHaveLength(7);
      for (const height of heights) expect(height).toBeCloseTo(width < 768 ? 44 : 36, 0);
      for (const action of await page.locator('[data-case-apply], [data-case-clear]').all()) {
        const box = await action.boundingBox();
        expect(box?.height).toBeCloseTo(width < 768 ? 44 : 36, 0);
      }
    });
  }

  test.describe(`coarse pointer (${locale})`, () => {
    test.use({ hasTouch: true, isMobile: true, viewport: { width: 1024, height: 900 } });

    test('Apply filters and Reset are touch sized', async ({ page }) => {
      await page.goto(authoringTreePath(locale));
      await expect(page.locator(`${ROWS} [data-case-key]`).first()).toBeVisible();
      const actions = page.locator('[data-case-apply], [data-case-clear]');
      await expect(actions).toHaveCount(2);
      for (const action of await actions.all()) {
        const box = await action.boundingBox();
        expect(box?.height).toBeCloseTo(44, 0);
      }
    });
  });

  test(`case status carries an icon and words, and the row shows its version (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(withVariants(authoringTreePath(locale), [`?node_id=${ROOT}`]));
    const pills = page.locator(`${ROWS} app-status-pill`);
    await expect(pills).toHaveCount(6);
    for (const pill of await pills.all()) {
      await expect(pill.locator('svg')).toHaveCount(1);
      await expect(pill).toHaveText(/\p{L}/u);
    }
    await expect(page.locator(`${ROWS} [data-case-version]`)).toHaveText(['r5', 'r2']);
    const current = page.locator(`[data-node-id="${ROOT}"] [data-scope]`);
    const mark = locale === 'vi' ? 'Phạm vi hiện tại' : 'Current scope';
    await expect(current).toContainText(mark);
    await expect(current).toHaveAccessibleName(new RegExp(`Thanh toán ${mark}$`));
  });

  for (const width of [1440, 900, 390]) {
    test(`no case status word or lifecycle count is cut off (${locale}, ${width})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      // The deepest node holds only a retired case: the longest word under the column's header.
      await page.goto(withVariants(authoringTreePath(locale), [`?node_id=${LEAF}`]));
      const words = page.locator(`${ROWS} app-status-pill, ${ROWS} app-status-pill *`);
      await expect(words.first()).toBeVisible();
      const cut = await words.evaluateAll((elements) =>
        elements
          .filter((element) => element.clientWidth > 0)
          .filter((element) => element.scrollWidth > element.clientWidth + 1)
          .map((element) => element.textContent?.trim() ?? ''),
      );
      expect(cut).toEqual([]);
      const strip = page.locator('.lifecycle-strip');
      const box = await strip.boundingBox();
      if (!box) throw new Error('Missing lifecycle strip.');
      for (const option of await strip.locator('.lifecycle-option').all()) {
        const bounds = await option.boundingBox();
        if (!bounds) throw new Error('Missing lifecycle option.');
        expect(bounds.x + bounds.width).toBeLessThanOrEqual(box.x + box.width + 1);
      }
    });
  }

  test(`a denied hierarchy says why the case list is withheld (${locale})`, async ({ page }) => {
    await page.goto(
      withVariants(authoringTreePath(locale), ['?fixture.variant.listAuthoringTree=forbidden']),
    );
    await expect(page.locator('[data-authoring-withheld]')).toHaveText(
      locale === 'vi'
        ? 'Không hiển thị ca kiểm thử thủ công vì không đọc được phân cấp dự án.'
        : 'Manual cases are not shown because the project hierarchy could not be read.',
    );
    await expect(page.locator('app-authoring-case-table')).toHaveCount(0);
    await expect(page.locator('[data-authoring-metrics]')).toHaveCount(0);
  });
}
