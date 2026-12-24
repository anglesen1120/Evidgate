// The shared filter popover stays inside the viewport: on a phone or a short desktop window the
// filters are taller than the space beside the trigger, so the panel has to scroll in itself.
import { expect, test, type Page } from '@playwright/test';

import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  settingsTabPath,
  waitForDialogAnimations,
  withVariant,
  type ShellLocale,
} from './support';

const SURFACES = [
  {
    name: 'audit',
    path: (locale: ShellLocale) => settingsTabPath(locale, 'audit'),
    ready: 'app-audit-page[data-audit-phase="ready"]',
  },
  {
    name: 'runs',
    path: (locale: ShellLocale) =>
      withVariant(
        localePath(locale, `/dev/run-list/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`),
        '?fixture.variant.listPermissions=settings-policy-readonly',
      ),
    ready: 'app-run-list-page[data-run-list-status="ready"]',
  },
] as const;

const SHORT_VIEWPORTS = [
  { width: 390, height: 667 },
  { width: 1440, height: 600 },
] as const;

const TRIGGER = 'app-filter-toolbar hlm-popover button';
const PANEL = '[role="dialog"]:has([data-filter-apply])';

async function openFilters(page: Page, path: string, ready: string) {
  await page.goto(path);
  await expect(page.locator(ready)).toBeVisible();
  await page.locator(TRIGGER).click();
  await expect(page.locator(PANEL)).toBeVisible();
  await waitForDialogAnimations(page, PANEL);
}

/** Panel, trigger and Apply boxes, plus the scroll extents of the panel and the document. */
function geometry(page: Page) {
  return page.evaluate(
    ([panelSelector, triggerSelector]) => {
      const panel = document.querySelector(panelSelector)!;
      const root = document.documentElement;
      const box = (element: Element) => element.getBoundingClientRect().toJSON() as DOMRect;
      return {
        panel: box(panel),
        trigger: box(document.querySelector(triggerSelector)!),
        apply: box(panel.querySelector('[data-filter-apply]')!),
        panelOverflowX: panel.scrollWidth - panel.clientWidth,
        panelOverflowY: panel.scrollHeight - panel.clientHeight,
        pageOverflowX: root.scrollWidth - root.clientWidth,
        pageScrollY: window.scrollY,
        viewportHeight: root.clientHeight,
      };
    },
    [PANEL, TRIGGER] as const,
  );
}

for (const surface of SURFACES) {
  for (const locale of LOCALES) {
    for (const viewport of SHORT_VIEWPORTS) {
      test(`${surface.name} filters scroll inside the viewport at ${viewport.width}x${viewport.height} (${locale})`, async ({
        page,
      }) => {
        await page.setViewportSize(viewport);
        await openFilters(page, surface.path(locale), surface.ready);

        const open = await geometry(page);
        expect(open.panel.top).toBeGreaterThanOrEqual(0);
        expect(open.panel.bottom).toBeLessThanOrEqual(open.viewportHeight);
        expect(open.panelOverflowX).toBeLessThanOrEqual(0);
        expect(open.pageOverflowX).toBeLessThanOrEqual(0);

        await page.locator(`${PANEL} [data-filter-apply]`).focus();
        const focused = await geometry(page);
        expect(focused.apply.top).toBeGreaterThanOrEqual(focused.panel.top);
        expect(focused.apply.bottom).toBeLessThanOrEqual(focused.panel.bottom);
        expect(focused.pageScrollY).toBe(open.pageScrollY);

        await page.keyboard.press('Escape');
        await expect(page.locator(PANEL)).toHaveCount(0);
        await expect(page.locator(TRIGGER)).toBeFocused();
      });
    }

    test(`${surface.name} filters need no scrolling in a tall viewport (${locale})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1440, height: 1100 });
      await openFilters(page, surface.path(locale), surface.ready);

      const open = await geometry(page);
      expect(open.panelOverflowY).toBeLessThanOrEqual(0);
      const gap =
        open.panel.top >= open.trigger.bottom
          ? open.panel.top - open.trigger.bottom
          : open.trigger.top - open.panel.bottom;
      expect(Math.round(gap)).toBe(4);
    });
  }
}
