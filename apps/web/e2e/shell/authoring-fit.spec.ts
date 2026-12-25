// One proof over the six authoring screens (feature tree, case editor, pending changes, generation,
// AI settings, import and export), in real Chromium against the FIXTURES build. The per-screen specs
// own behaviour; this file owns the cross-screen claims, so a screen cannot drop out of one of them:
//   axe (colour-contrast and target size enabled) is clean in light and dark, en and vi, at
//        desktop and at the 320px reflow width;
//   no sideways scroll at 1440/900/768/390 with the screen's longest strings, with every text
//        lengthened by 40%, and with text at 200%, and no control is cut off or spills its box;
//   a status is an icon plus words, never a colour alone.
import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  type ShellLocale,
} from './support';

const WIDTHS = [1440, 900, 768, 390] as const;
/** Writes are desktop only below 768px, so a driven state is reached here and then resized. */
const DESKTOP = { width: 1440, height: 1000 } as const;
/** Tall enough that sticky chrome never overlaps the controls axe measures (target size). */
const TALL = { width: 1280, height: 2400 } as const;
/** The WCAG 1.4.10 reflow width the rendered contrast/target gate also uses. */
const REFLOW = { width: 320, height: 2400 } as const;

const PROJECT = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;
const EDITOR = `${PROJECT}/authoring/cases/a4430000-0000-4000-8000-000000000001?fixture.variant.listPermissions=authoring-editor-write`;
const GENERATION = `${PROJECT}/generation?run=018f0000-0000-7000-8000-0000b74210`;
const AI_SETTINGS = `${PROJECT}/ai-settings?fixture.variant.listPermissions=ai-settings-write`;
const IMPORT_EXPORT = `${PROJECT}/authoring/import-export`;

const LONG_TEXT =
  'Xác nhận đơn hàng hiển thị đầy đủ tổng tiền bao gồm phí vận chuyển và khuyến mãi '.repeat(4);
const CSV_HEADER =
  'kind,key,parent_key,item_key,node_kind,title,description,precondition,steps,priority,state,code,position';

type State = (page: Page, locale: ShellLocale) => Promise<void>;

interface Screen {
  readonly id: string;
  readonly filled: State;
  readonly longest: State;
  /** Whether the filled state is expected to show at least one status element. */
  readonly status: boolean;
}

async function visit(page: Page, locale: ShellLocale, path: string, ready: string): Promise<void> {
  await page.goto(localePath(locale, path));
  await expect(page.locator(ready).first()).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
}

const editor: State = (page, locale) => visit(page, locale, EDITOR, 'app-editor-record-summary');
const aiSettings: State = (page, locale) => visit(page, locale, AI_SETTINGS, '#ai-writing_style');

/** Picks a CSV and previews it; the preview and the version history are the filled screen. */
async function previewImport(
  page: Page,
  locale: ShellLocale,
  name: string,
  title: string,
): Promise<void> {
  await visit(page, locale, IMPORT_EXPORT, '[data-import-file]');
  await page.locator('[data-import-file]').setInputFiles({
    name,
    mimeType: 'text/csv',
    buffer: Buffer.from(`${CSV_HEADER}\nnode,n1,,,module,${title},,,,,,,0\n`),
  });
  await page.locator('[data-import-preview]').click();
  await expect(page.locator('app-import-preview')).toBeVisible();
  await expect(page.locator('[data-import-history]')).toBeVisible();
}

const exportTab: State = async (page, locale) => {
  await visit(page, locale, IMPORT_EXPORT, '[data-impex-export-tab]');
  await page.locator('[data-impex-export-tab]').click();
  await expect(page.locator('[data-export-download]')).toBeVisible();
};

const SCREENS: readonly Screen[] = [
  {
    id: 'feature tree',
    status: true,
    filled: (page, locale) =>
      visit(
        page,
        locale,
        `${PROJECT}/authoring?node_id=018f0000-0000-7000-8000-000000000101`,
        'app-authoring-case-rows [data-row-id]',
      ),
    longest: (page, locale) =>
      visit(
        page,
        locale,
        `${PROJECT}/authoring?node_id=018f0000-0000-7000-8000-000000000107`,
        '[data-authoring-breadcrumb] [data-node-details]',
      ),
  },
  {
    id: 'case editor',
    status: true,
    filled: editor,
    async longest(page, locale) {
      await editor(page, locale);
      await page.locator('#case-title').fill(LONG_TEXT);
      await page.locator('#case-step-0-action').fill(LONG_TEXT + 'x'.repeat(200));
      await page.locator('#case-reason').fill(LONG_TEXT);
    },
  },
  {
    id: 'pending changes',
    status: true,
    filled: (page, locale) =>
      visit(page, locale, `${PROJECT}/pending-changes`, '[data-pending-preview]'),
    longest: (page, locale) =>
      visit(
        page,
        locale,
        `${PROJECT}/pending-changes?fixture.variant.listAuthoringChanges=hostile`,
        '[data-pending-preview]',
      ),
  },
  {
    id: 'generation',
    status: true,
    filled: (page, locale) =>
      visit(
        page,
        locale,
        `${GENERATION}09&fixture.variant.listChecklistItems=cases-ready&fixture.variant.getManualCase=cases-ready`,
        'app-generation-page [data-draft]',
      ),
    longest: (page, locale) =>
      visit(
        page,
        locale,
        `${GENERATION}0a&fixture.variant.listChecklistItems=hostile-text`,
        'app-generation-page [data-draft]',
      ),
  },
  {
    id: 'AI settings',
    status: true,
    filled: aiSettings,
    async longest(page, locale) {
      await aiSettings(page, locale);
      await page
        .locator('#ai-environment_url')
        .fill(`https://staging.example.test/${'checkout-and-payment-confirmation/'.repeat(6)}`);
    },
  },
  {
    id: 'import',
    status: false,
    filled: (page, locale) => previewImport(page, locale, 'authoring.csv', 'Checkout'),
    longest: (page, locale) =>
      previewImport(
        page,
        locale,
        `${'quy-trinh-thanh-toan-va-xac-thuc-don-hang-'.repeat(3)}ban-cuoi.csv`,
        'Thanh toán và xác thực đơn hàng quốc tế '.repeat(4),
      ),
  },
  { id: 'export', status: false, filled: exportTab, longest: exportTab },
];

/** How far the document or the route's own region scrolls sideways; 0 or less means not at all. */
async function sidewaysScroll(page: Page): Promise<number> {
  return page.evaluate(() => {
    const main = document.querySelector('#main-content');
    return Math.max(
      document.documentElement.scrollWidth - innerWidth,
      document.body.scrollWidth - innerWidth,
      main ? main.scrollWidth - main.clientWidth - 1 : 0,
    );
  });
}

/** Two frames, then every finite transition: a resized shell closes its drawer over time. */
async function settle(page: Page): Promise<void> {
  await page.evaluate(async () => {
    const frame = () => new Promise((resolve) => requestAnimationFrame(resolve));
    await frame();
    await frame();
    const finite = document
      .getAnimations()
      .filter((animation) => animation.effect?.getComputedTiming().iterations !== Infinity);
    await Promise.all(finite.map((animation) => animation.finished.catch(() => null)));
    await frame();
  });
}

/**
 * Controls and status pills of the screen (the route region and its dialogs) whose text leaves
 * their box, that an ancestor cuts off, or that sit beyond the viewport with nothing to scroll
 * them into view. Elided text passes only where a title or a full-value popover discloses it.
 */
async function clippedControls(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const slack = 1.5;
    const controls =
      'button, a[href], input:not([type="hidden"]), select, textarea, summary, [role="button"], ' +
      '[role="tab"], [role="combobox"], [role="checkbox"], [role="radio"], [role="switch"], ' +
      '[role="menuitem"], .status-pill';
    const srOnly = (node: Element): boolean => {
      for (let at: Element | null = node; at; at = at.parentElement) {
        const rect = at.getBoundingClientRect();
        if (getComputedStyle(at).position === 'absolute' && rect.width <= 1) return true;
      }
      return false;
    };
    const spills = (control: Element, box: DOMRect): boolean => {
      const walker = document.createTreeWalker(control, NodeFilter.SHOW_TEXT);
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        const parent = node.parentElement;
        if (!node.textContent?.trim() || !parent?.checkVisibility() || srOnly(parent)) continue;
        let elided: Element | null = parent;
        while (elided && elided !== control && getComputedStyle(elided).textOverflow !== 'ellipsis')
          elided = elided.parentElement;
        if (elided && getComputedStyle(elided).textOverflow === 'ellipsis') {
          if (elided.closest('[title], .spartan-badge--clipped, .clipped[role="button"]')) continue;
          if (elided.scrollWidth <= elided.clientWidth) continue;
          return true;
        }
        const range = document.createRange();
        range.selectNodeContents(node);
        for (const rect of range.getClientRects()) {
          if (rect.left < box.left - slack || rect.right > box.right + slack) return true;
          // The line box may exceed a tight control by its half-leading; the glyphs may not.
          if (rect.top < box.top - 4 || rect.bottom > box.bottom + 4) return true;
        }
      }
      return false;
    };
    const cutBy = (control: Element, box: DOMRect): string | null => {
      let scrollsX = false;
      let scrollsY = false;
      for (let node = control.parentElement; node && node !== document.body;) {
        const style = getComputedStyle(node);
        const outer = node.getBoundingClientRect();
        const name = `<${node.localName} class="${node.getAttribute('class') ?? ''}">`;
        scrollsX ||= style.overflowX === 'auto' || style.overflowX === 'scroll';
        scrollsY ||= style.overflowY === 'auto' || style.overflowY === 'scroll';
        const hidesX = style.overflowX === 'hidden' || style.overflowX === 'clip';
        const hidesY = style.overflowY === 'hidden' || style.overflowY === 'clip';
        if (
          !scrollsX &&
          hidesX &&
          (box.left < outer.left - slack || box.right > outer.right + slack)
        )
          return `cut sideways by ${name}`;
        if (
          !scrollsY &&
          hidesY &&
          (box.top < outer.top - slack || box.bottom > outer.bottom + slack)
        )
          return `cut vertically by ${name}`;
        node = node.parentElement;
      }
      if (!scrollsX && (box.right > innerWidth + slack || box.left < -slack))
        return 'outside the viewport';
      return null;
    };
    const found: string[] = [];
    const inScreen = '#main-content, .cdk-overlay-container';
    for (const control of document.querySelectorAll(controls)) {
      if (!control.closest(inScreen)) continue;
      if (!control.checkVisibility({ visibilityProperty: true })) continue;
      if (control.closest('[inert], [aria-hidden="true"]') || srOnly(control)) continue;
      const box = control.getBoundingClientRect();
      // A skip link or a closed drawer waits off screen until it is focused or opened.
      if (box.width <= 1 || box.height <= 1 || box.bottom <= 0 || box.right <= 0) continue;
      const field = control.matches('input, textarea, select');
      const reason = !field && spills(control, box) ? 'text leaves its box' : cutBy(control, box);
      if (!reason) continue;
      const hooks = [...control.attributes]
        .filter((attribute) => /^(data-|id$|class$|role$)/.test(attribute.name))
        .map((attribute) => `[${attribute.name}="${attribute.value}"]`)
        .join('');
      const text = (control.textContent ?? '').trim().replace(/\s+/g, ' ').slice(0, 40);
      found.push(
        `<${control.localName}>${hooks} "${text}" ${Math.round(box.width)}x${Math.round(box.height)}: ${reason}`,
      );
    }
    return found;
  });
}

/** Every text in the page grows by 40%, in words, as a longer translation would. */
async function lengthenCopy(page: Page): Promise<void> {
  await page.evaluate(() => {
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const text = (node.textContent ?? '').trim();
      if (!text || node.parentElement?.closest('script, style, textarea')) continue;
      node.textContent = `${node.textContent} ${text.slice(0, Math.ceil(text.length * 0.4))}`;
    }
  });
}

/**
 * Text-only zoom to 200%: the type tokens are pixel values, which a root font size cannot move,
 * so every element's computed size and line height are doubled.
 */
async function doubleTextSize(page: Page): Promise<void> {
  await page.evaluate(() => {
    const measured = [...document.body.querySelectorAll<HTMLElement>('*')].map((element) => {
      const style = getComputedStyle(element);
      return {
        element,
        size: Number.parseFloat(style.fontSize),
        line: Number.parseFloat(style.lineHeight),
      };
    });
    for (const { element, size, line } of measured) {
      element.style?.setProperty('font-size', `${size * 2}px`, 'important');
      if (!Number.isNaN(line))
        element.style?.setProperty('line-height', `${line * 2}px`, 'important');
    }
  });
}

/** Opens a state on the desktop layout, resizes it to each width, and collects what does not fit. */
async function expectFitsEveryWidth(
  page: Page,
  locale: ShellLocale,
  open: State,
  context: string,
  stretch?: (page: Page) => Promise<void>,
): Promise<void> {
  const defects: string[] = [];
  for (const width of WIDTHS) {
    await page.setViewportSize(DESKTOP);
    await open(page, locale);
    await page.setViewportSize({ width, height: width < 768 ? 844 : 1000 });
    await expect(page.locator('#main-content h1').first()).toBeAttached();
    await settle(page);
    await stretch?.(page);
    await settle(page);
    const over = await sidewaysScroll(page);
    if (over > 0) defects.push(`${width}px: scrolls sideways by ${over}px`);
    for (const clipped of await clippedControls(page)) defects.push(`${width}px: ${clipped}`);
  }
  expect(defects, `${context} ${locale}`).toEqual([]);
}

for (const screen of SCREENS) {
  test.describe(`authoring fit: ${screen.id}`, () => {
    for (const locale of LOCALES) {
      for (const theme of THEMES) {
        test(`axe incl. contrast and target size is clean (${locale}, ${theme})`, async ({
          page,
        }) => {
          await seedStoredTheme(page, theme);
          await page.setViewportSize(TALL);
          await screen.filled(page, locale);
          await expect(page.locator('html')).toHaveAttribute('lang', locale);
          if (theme === 'dark')
            await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
          await expectNoA11yViolations(page, `${screen.id} ${locale} ${theme} 1280px`);
          await page.setViewportSize(REFLOW);
          await settle(page);
          await expectNoA11yViolations(page, `${screen.id} ${locale} ${theme} 320px`);
          expect(await sidewaysScroll(page), `${screen.id} 320px reflow`).toBeLessThanOrEqual(0);
        });
      }

      test(`longest strings fit 1440/900/768/390 (${locale})`, async ({ page }) => {
        await expectFitsEveryWidth(page, locale, screen.longest, `${screen.id} longest strings`);
      });

      test(`copy 40% longer fits 1440/900/768/390 (${locale})`, async ({ page }) => {
        await expectFitsEveryWidth(page, locale, screen.filled, `${screen.id} +40%`, lengthenCopy);
      });

      test(`200% text fits 1440/900/768/390 (${locale})`, async ({ page }) => {
        await expectFitsEveryWidth(
          page,
          locale,
          screen.filled,
          `${screen.id} 200% text`,
          doubleTextSize,
        );
      });

      test(`every status element has an icon and a text label (${locale})`, async ({ page }) => {
        await page.setViewportSize(TALL);
        await screen.filled(page, locale);
        const statuses = page.locator('.status-pill, [hlmalert], app-inline-feedback [role]');
        if (screen.status) await expect(statuses.first()).toBeVisible();
        const facts = await statuses.evaluateAll((elements) =>
          elements
            .filter((element) => element.checkVisibility())
            .map((element) => ({
              text: (element.textContent ?? '').trim(),
              icon: element.querySelector('hlm-icon svg, app-shell-icon svg') !== null,
              hidden: element.closest('[aria-hidden="true"]') !== null,
            })),
        );
        if (screen.status) expect(facts.length, `${screen.id} shows a status`).toBeGreaterThan(0);
        for (const fact of facts) {
          expect(fact.text, `${screen.id} status without a text label`).not.toBe('');
          expect(fact.icon, `${screen.id} status "${fact.text}" has no icon`).toBe(true);
          expect(fact.hidden, `${screen.id} status "${fact.text}" is hidden from AT`).toBe(false);
        }
      });
    }
  });
}
