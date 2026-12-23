// What a phone width, a dialog with no body and a scope that cannot be restored look like on the
// role profile editor, in both languages and themes.
import { expect, test, type Locator, type Page } from '@playwright/test';
import {
  expectCleanAtBothWidths,
  open,
  PAYMENTS,
  PROFILES,
  sent,
  WRITER,
} from './role-profiles.support';
import { chooseScope, scopeControl } from './scope-controls';
import { ORG_LUMEN, PROJECT_STOREFRONT, seedStoredTheme, type ShellLocale } from './support';

const EDITOR = `${PROFILES}/${PAYMENTS}`;
const INSTRUCTIONS = '#role-instructions';
const SAVES = /\/role-profiles\/[^/]+$/;
const OPENED_SAVES = new RegExp(`/projects/${PROJECT_STOREFRONT}/role-profiles/${PAYMENTS}$`);
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1440, height: 900 };

/** Lines drawn between the header and the buttons of a dialog that has no body between them. */
function dividers(dialog: Locator): Promise<number> {
  return dialog.evaluate((element) => {
    const header = element.querySelector('[data-slot="dialog-header"]')!;
    const footer = element.querySelector('[data-slot="dialog-footer"]')!;
    return [
      parseFloat(getComputedStyle(header).borderBottomWidth),
      parseFloat(getComputedStyle(footer).borderTopWidth),
    ].filter((width) => width > 0).length;
  });
}

/** The parts of an elided identifier that are cut off by their box, beyond the ellipsis. */
function clipped(identifier: Locator): Promise<readonly string[]> {
  return identifier.evaluate((element) => {
    const head = element.querySelector<HTMLElement>('.preview-head')!;
    const tail = element.querySelector<HTMLElement>('.preview-tail')!;
    const cut: string[] = [];
    if (head.scrollWidth > head.clientWidth) cut.push('head');
    const text = tail.firstElementChild!.getBoundingClientRect().width;
    if (text > tail.getBoundingClientRect().width + 0.5) cut.push('tail');
    return cut;
  });
}

/** The unoptimised fixtures build keeps Angular's debug globals, which reach the toggles. */
declare global {
  interface Window {
    ng?: {
      getInjector(element: Element): unknown;
      ɵgetInjectorResolutionPath(injector: unknown): readonly {
        readonly records?: ReadonlyMap<unknown, { readonly value: unknown } | null>;
      }[];
    };
  }
}

/** Makes one fixture operation answer another way from the next request on. */
function serveVariant(page: Page, operation: string, name: string | null): Promise<void> {
  return page.evaluate(
    ([id, variant]) => {
      const debug = window.ng;
      const host = document.querySelector('app-role-profile-editor-page');
      const path = debug && host ? debug.ɵgetInjectorResolutionPath(debug.getInjector(host)) : [];
      for (const injector of path) {
        for (const record of injector.records?.values() ?? []) {
          const value = record?.value;
          if (value && typeof value === 'object' && 'setVariant' in value) {
            const select = value.setVariant;
            if (typeof select !== 'function') continue;
            select.call(value, id, variant);
            return;
          }
        }
      }
      throw new Error('the fixture toggles are not in this build');
    },
    [operation, name] as const,
  );
}

async function openEditor(page: Page, locale: ShellLocale, theme: 'light' | 'dark') {
  await seedStoredTheme(page, theme);
  await open(page, EDITOR, [WRITER], locale);
  await expect(page.locator(INSTRUCTIONS)).toBeVisible();
}

for (const locale of ['vi', 'en'] as const) {
  for (const theme of ['light', 'dark'] as const) {
    test(`${locale} ${theme}: a confirmation without a body draws one divider`, async ({
      page,
    }) => {
      await openEditor(page, locale, theme);
      const dialog = page.getByRole('alertdialog');

      for (const action of ['retire', 'reactivate']) {
        await page.locator(`[data-role-retire="${action}"]`).click();
        await expect(dialog).toBeVisible();
        expect(await dividers(dialog), `${action} 1440`).toBe(1);
        await page.locator('[data-role-retire-confirm]').click();
        await expect(dialog).toHaveCount(0);
      }

      await page.locator(INSTRUCTIONS).fill('Unsaved.');
      for (const size of [DESKTOP, PHONE]) {
        await page.setViewportSize(size);
        await page.locator('[data-role-back]').click();
        await expect(dialog).toBeVisible();
        expect(await dividers(dialog), `leave ${size.width}`).toBe(1);
        await page.locator('[data-leave-cancel]').click();
        await expect(dialog).toHaveCount(0);
      }
    });

    test(`${locale} ${theme}: the author id is not cut off`, async ({ page }) => {
      await openEditor(page, locale, theme);
      for (const size of [DESKTOP, PHONE]) {
        await page.setViewportSize(size);
        const current = page.locator('[data-role-provenance] [data-role-meta="author"]');
        await expect.poll(() => clipped(current), { message: `current ${size.width}` }).toEqual([]);

        await page.locator('[data-role-history-tab]').click();
        const row = page.locator('[data-role-history] app-copyable-identifier').first();
        await expect.poll(() => clipped(row), { message: `history ${size.width}` }).toEqual([]);
        await page.locator('[data-role-profile-tab]').click();
      }
    });

    test(`${locale} ${theme}: a scope that cannot come back says why and writes nothing`, async ({
      page,
    }) => {
      await openEditor(page, locale, theme);
      await page.locator(INSTRUCTIONS).fill('Draft for the opened project.');

      await chooseScope(page, scopeControl(page, 0), ORG_LUMEN);
      await expect(page.getByRole('alertdialog')).toBeVisible();
      await serveVariant(page, 'listProjects', 'onboarding-forbidden');
      await page.locator('[data-leave-cancel]').click();

      const notice = page.locator('[data-role-scope-lost]');
      const save = page.locator('[data-role-save]');
      await expect(notice).toBeVisible();
      await expect(save).toHaveAttribute('aria-disabled', 'true');
      await expect(page.locator('[data-role-retire="retire"]')).toBeDisabled();
      await expect(page.locator(INSTRUCTIONS)).toHaveValue('Draft for the opened project.');
      // A forced click and the keyboard reach the handler; neither may send a write.
      await save.click({ force: true });
      await page.locator('#role-name').press('Enter');
      expect(await sent(page, 'PUT', SAVES)).toHaveLength(0);
      await expectCleanAtBothWidths(page, `${locale} ${theme} scope lost`);
      await page.setViewportSize(PHONE);
      await expect(notice).toBeVisible();
      await page.setViewportSize(DESKTOP);

      await serveVariant(page, 'listProjects', null);
      await page.locator('[data-role-scope-retry]').click();
      await expect(notice).toHaveCount(0);
      await expect(save).not.toHaveAttribute('aria-disabled', 'true');
      await save.click();
      await expect.poll(async () => (await sent(page, 'PUT', SAVES)).length).toBe(1);
      expect(await sent(page, 'PUT', OPENED_SAVES)).toHaveLength(1);
    });
  }
}
