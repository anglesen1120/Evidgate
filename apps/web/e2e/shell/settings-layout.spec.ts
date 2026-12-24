import { expect, test, type Locator } from '@playwright/test';
import { MEMBER_ROWS, openMemberMenu } from './member-controls';
import {
  LOCALES,
  ORG_ACME,
  SETTINGS_ADMIN_GRANTS,
  SETTINGS_AUDIT_ONLY_GRANTS,
  membersPath,
  seedStoredTheme,
  settingsTabPath,
  withVariants,
} from './support';

async function comparisonBudgets(matrix: Locator) {
  return matrix.evaluate((table) => {
    const headers = [
      ...table.querySelectorAll<HTMLTableCellElement>('thead th[data-column-role="status"]'),
    ];
    return headers.map((header) => {
      const cells = [...table.querySelectorAll<HTMLTableRowElement>('tbody tr')]
        .map((row) => row.cells[header.cellIndex])
        .filter((cell): cell is HTMLTableCellElement => !!cell);
      const contents = [
        header,
        ...cells.map((cell) => cell.querySelector('span:not(.record-label)')),
      ];
      const textWidth = Math.max(
        ...contents.map((content) => {
          if (!content) return 0;
          const range = document.createRange();
          range.selectNodeContents(content);
          return range.getBoundingClientRect().width;
        }),
      );
      const insets = Math.max(
        ...[header, ...cells].map((cell) => {
          const style = getComputedStyle(cell);
          return (
            parseFloat(style.paddingLeft) +
            parseFloat(style.paddingRight) +
            parseFloat(style.borderLeftWidth) +
            parseFloat(style.borderRightWidth)
          );
        }),
      );
      return {
        label: header.textContent,
        width: header.getBoundingClientRect().width,
        textWidth,
        insets,
      };
    });
  });
}

for (const locale of LOCALES) {
  test(`audit CSV stays intrinsic on both routes (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await seedStoredTheme(page, 'dark');
    for (const path of [`/${locale}/orgs/${ORG_ACME}/audit`, settingsTabPath(locale, 'audit')]) {
      await page.goto(withVariants(path, [SETTINGS_AUDIT_ONLY_GRANTS]));
      const action = page.locator('app-audit-export [data-audit-export]');
      await expect(action).toBeVisible();
      await page.evaluate(() => document.fonts.ready);
      const size = await action.evaluate((button) => {
        const bounds = button.getBoundingClientRect();
        // The export host and its wrapper are display: contents and have no box of their own.
        let grid = button.parentElement;
        while (grid && getComputedStyle(grid).display === 'contents') grid = grid.parentElement;
        if (!grid) throw new Error('Expected the export action grid');
        const parent = grid.getBoundingClientRect();
        const range = document.createRange();
        range.selectNodeContents(button);
        const text = range.getBoundingClientRect();
        const style = getComputedStyle(button);
        const insets =
          parseFloat(style.paddingLeft) +
          parseFloat(style.paddingRight) +
          parseFloat(style.borderLeftWidth) +
          parseFloat(style.borderRightWidth);
        return {
          width: bounds.width,
          right: bounds.right,
          parentRight: parent.right,
          content: text.width + insets,
          textHeight: text.height,
          lineHeight: parseFloat(style.lineHeight),
        };
      });
      expect(size.width).toBeLessThanOrEqual(size.content + 2);
      expect(size.textHeight).toBeLessThanOrEqual(size.lineHeight + 1);
      // At this width the export row is two columns: the action fills the trailing auto column.
      expect(Math.abs(size.right - size.parentRight)).toBeLessThanOrEqual(1);
    }
  });

  test(`member menu labels stay whole and start aligned (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await seedStoredTheme(page, 'dark');
    await page.goto(withVariants(membersPath(locale), [SETTINGS_ADMIN_GRANTS]));
    const row = page
      .locator(MEMBER_ROWS)
      .filter({ has: page.locator('[data-members-actions]') })
      .first();
    await openMemberMenu(page, row);
    const menu = page.getByRole('menu');
    await expect(menu).toBeVisible();
    await menu.evaluate(async (node) => {
      await Promise.all(
        node.getAnimations({ subtree: true }).map((animation) => animation.finished),
      );
    });
    const items = menu.getByRole('menuitem');
    await expect(items.first()).toBeVisible();
    for (const item of await items.all()) {
      await expect(item).toHaveCSS('text-align', 'start');
      await expect(item).toHaveCSS('justify-content', /^(?:flex-start|flow-start|start)$/);
      await expect(item).toHaveCSS('white-space', 'nowrap');
      const bounds = await item.evaluate((node) => {
        const range = document.createRange();
        range.selectNodeContents(node);
        const style = getComputedStyle(node);
        const label = range.getBoundingClientRect();
        const start =
          node.getBoundingClientRect().left + node.clientLeft + parseFloat(style.paddingLeft);
        return {
          startOffset: label.left - start,
          available:
            node.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight),
          width: label.width,
        };
      });
      expect(Math.abs(bounds.startOffset)).toBeLessThanOrEqual(1);
      expect(bounds.width).toBeLessThanOrEqual(bounds.available + 1);
    }
    await page.keyboard.press('Escape');
    await expect(menu).not.toBeVisible();
  });

  test(`role matrix budgets stay intrinsic and responsive (${locale})`, async ({ page }) => {
    await seedStoredTheme(page, 'dark');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(withVariants(membersPath(locale), [SETTINGS_ADMIN_GRANTS]));
    const matrix = page.locator('[data-members-matrix]');
    await expect(matrix).toBeVisible();
    await page.evaluate(() => document.fonts.ready);
    // A wide container shows every role column, each at its intrinsic width and without scrolling.
    const budgets = await comparisonBudgets(matrix);
    expect(budgets.length).toBeGreaterThan(0);
    for (const budget of budgets)
      expect(budget.width, budget.label ?? 'Role').toBeLessThanOrEqual(
        budget.textWidth + budget.insets + 2,
      );
    const region = page.locator('#members-full-matrix');
    expect(await region.evaluate((node) => node.scrollWidth <= node.clientWidth)).toBe(true);
    // Narrower containers stack each member's roles as labelled records instead of scrolling.
    const expand = page.locator('[aria-controls="members-full-matrix"]');
    for (const width of [1024, 768, 390]) {
      await page.setViewportSize({ width, height: 1000 });
      await expect(page.locator('[data-members-granted-summary]')).toBeVisible();
      await expand.click();
      await expect(expand).toHaveAttribute('aria-expanded', 'true');
      for (const cell of await matrix.locator('tbody td').all()) {
        await expect(cell).toHaveCSS('display', 'grid');
        await expect(cell.locator('.record-label')).toBeVisible();
        expect(await cell.evaluate((node) => node.style.getPropertyValue('inline-size'))).toBe('');
      }
      expect(await region.evaluate((node) => node.scrollWidth <= node.clientWidth)).toBe(true);
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= document.documentElement.clientWidth,
        ),
      ).toBe(true);
      await expand.click();
    }
  });
}
