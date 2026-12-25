import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  colourOnlyStatuses,
  documentOverflow,
  enlargeText,
  FIT_WIDTHS,
  fitViewport,
  inflateCopy,
  shot,
  shotName,
} from './runs-fit.support';
import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  waitForDialogAnimations,
  withVariants,
} from './support';

// The fit proof of the test catalog and the mapping resolution queue: every state each screen can
// reach, at the four widths, in both languages and both themes.

const CATALOG = `/dev/catalog-list/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;
const CASE = (n: string) => `018f0000-0000-7000-8000-00000000ca${n}`;
const MAPPING = (n: number) => `018f0000-0000-7000-8000-0000000ab00${n}`;
const DIALOG = '[role="dialog"], [role="alertdialog"]';
const WIDE = [1440, 900, 768] as const;

interface State {
  readonly screen: 'catalog' | 'mapping';
  readonly name: string;
  readonly query?: readonly string[];
  readonly ready: string;
  readonly open?: (page: Page) => Promise<void>;
  /** Writes are desktop-only, so a write state has no narrow rendering. */
  readonly widths?: readonly number[];
}

const list = (operation: string, variant: string) => `?fixture.variant.${operation}=${variant}`;

/** `case:write` and `membership:read`: the session that can actually assign an owner. */
const OWNER = list('listPermissions', 'catalog-owner');

async function openCase(page: Page, id: string, mode: 'view' | 'edit'): Promise<void> {
  await page.locator(`[data-row-id="${id}"] [data-catalog-${mode}]`).click();
  await waitForDialogAnimations(page, DIALOG);
}

/** Picks another owner for the unassigned case and saves; the fixture decides the answer. */
async function saveOwner(page: Page): Promise<void> {
  await openCase(page, CASE('02'), 'edit');
  await page.locator('#catalog-record-owner').click();
  await page.getByRole('option').last().click();
  await page.locator('[data-catalog-save]').click();
}

async function openMapping(page: Page, n: number): Promise<void> {
  await page.locator(`[data-row-id="${MAPPING(n)}"] [data-testid="mapping-open"]`).click();
  await waitForDialogAnimations(page, DIALOG);
}

async function bind(page: Page): Promise<void> {
  await openMapping(page, 1);
  await page.locator('[data-testid="mapping-bind"]').click();
}

const CATALOG_ROWS = 'app-case-list-table [data-row-id]';
const MAPPING_ROWS = '[data-testid="mapping-identity"]';

/** The one assignment the corpus confirms: the first case, to the second member. */
async function confirmOwner(page: Page): Promise<void> {
  await openCase(page, CASE('01'), 'edit');
  await page.locator('#catalog-record-owner').click();
  await page.getByRole('option', { name: 'qa@acme.test', exact: true }).click();
  await page.locator('[data-catalog-save]').click();
}

const refusedWrite = (name: string, variant: string): State => ({
  screen: 'catalog',
  name,
  query: [OWNER, list('updateCase', variant)],
  ready: '#catalog-record-error app-inline-feedback',
  open: saveOwner,
  widths: WIDE,
});

const refusedDecision = (name: string, variant: string): State => ({
  screen: 'mapping',
  name,
  query: [list('resolveCaseImportMapping', variant)],
  ready: '[data-testid="mapping-refusal"]',
  open: bind,
  widths: WIDE,
});

const STATES: readonly State[] = [
  { screen: 'catalog', name: 'default', query: [OWNER], ready: CATALOG_ROWS },
  { screen: 'catalog', name: 'blocked-no-member-read', ready: '#catalog-owner-help' },
  {
    screen: 'catalog',
    name: 'loading',
    // Latency is per session call too, so the page is up a few calls before the list answers.
    query: ['?fixture.latency=4000'],
    ready: 'app-case-list-page app-loading-pattern',
  },
  {
    screen: 'catalog',
    name: 'first-visit-empty',
    query: [list('listCases', 'empty')],
    ready: 'app-empty-pattern',
  },
  {
    screen: 'catalog',
    name: 'no-match',
    query: ['?q=no-such-identity'],
    ready: 'app-empty-pattern',
  },
  { screen: 'catalog', name: 'archived', query: ['?status=archived'], ready: CATALOG_ROWS },
  {
    screen: 'catalog',
    name: 'forbidden-403',
    query: [list('listCases', 'forbidden')],
    ready: 'app-forbidden-pattern',
  },
  {
    screen: 'catalog',
    name: 'not-found-404',
    query: [list('listCases', 'not-found')],
    ready: 'app-not-found-pattern',
  },
  {
    screen: 'catalog',
    name: 'rate-limited-429',
    query: [list('listCases', 'rate-limited')],
    ready: 'app-retry-after',
  },
  {
    screen: 'catalog',
    name: 'unavailable-503',
    query: [list('listCases', 'unavailable')],
    ready: 'app-retry-after',
  },
  {
    screen: 'catalog',
    name: 'blocked-no-write',
    query: [list('listPermissions', 'settings-policy-readonly')],
    ready: '#catalog-owner-help',
  },
  {
    screen: 'catalog',
    name: 'record-unavailable',
    query: [`?record=case:${CASE('99')}&mode=view`],
    ready: 'app-case-list-page [role="status"] button',
  },
  {
    screen: 'catalog',
    name: 'view-dialog',
    query: [OWNER],
    ready: '[data-catalog-rename]',
    open: (page) => openCase(page, CASE('01'), 'view'),
  },
  {
    screen: 'catalog',
    name: 'view-dialog-history-failed',
    query: [OWNER, list('getCase', 'unavailable')],
    ready: '[role="dialog"] app-case-rename-history app-inline-feedback',
    open: (page) => openCase(page, CASE('01'), 'view'),
  },
  {
    screen: 'catalog',
    name: 'edit-dialog',
    query: [OWNER],
    ready: '[data-catalog-save]',
    open: (page) => openCase(page, CASE('01'), 'edit'),
    widths: WIDE,
  },
  {
    screen: 'catalog',
    name: 'discard-dialog',
    query: [OWNER],
    ready: '[data-catalog-discard]',
    open: async (page) => {
      await openCase(page, CASE('02'), 'edit');
      await page.locator('#catalog-record-owner').click();
      await page.getByRole('option').last().click();
      await page.locator('[data-catalog-cancel]').click();
    },
    widths: WIDE,
  },
  {
    screen: 'catalog',
    name: 'write-saved',
    query: [OWNER],
    ready: '[data-testid="catalog-owner-saved"]',
    open: confirmOwner,
    widths: WIDE,
  },
  {
    screen: 'catalog',
    name: 'view-dialog-no-write',
    query: [list('listPermissions', 'settings-policy-readonly')],
    ready: '#catalog-record-edit-reason',
    open: (page) => openCase(page, CASE('01'), 'view'),
    widths: WIDE,
  },
  refusedWrite('write-403', 'forbidden'),
  refusedWrite('write-409', 'conflict'),
  refusedWrite('write-412', 'precondition-failed'),
  { screen: 'mapping', name: 'default', ready: MAPPING_ROWS },
  {
    screen: 'mapping',
    name: 'loading',
    query: ['?fixture.latency=4000'],
    ready: 'app-case-mapping-page app-loading-pattern',
  },
  {
    screen: 'mapping',
    name: 'step-done-empty',
    query: [list('listCaseImportMappings', 'empty')],
    ready: 'app-empty-pattern',
  },
  {
    screen: 'mapping',
    name: 'linked-row-missing',
    query: [`?id=${MAPPING(6)}`],
    ready: '[data-testid="mapping-highlight-missing"]',
  },
  { screen: 'mapping', name: 'mapped', query: ['?state=mapped'], ready: MAPPING_ROWS },
  {
    screen: 'mapping',
    name: 'long-names',
    query: [list('listCaseImportMappings', 'long-names')],
    ready: MAPPING_ROWS,
  },
  {
    screen: 'mapping',
    name: 'paged',
    query: [list('listCaseImportMappings', 'paged')],
    ready: MAPPING_ROWS,
  },
  {
    screen: 'mapping',
    name: 'forbidden-403',
    query: [list('listCaseImportMappings', 'forbidden')],
    ready: 'app-forbidden-pattern',
  },
  {
    screen: 'mapping',
    name: 'not-found-404',
    query: [list('listCaseImportMappings', 'not-found')],
    ready: 'app-not-found-pattern',
  },
  {
    screen: 'mapping',
    name: 'rate-limited-429',
    query: [list('listCaseImportMappings', 'rate-limited')],
    ready: 'app-retry-after',
  },
  {
    screen: 'mapping',
    name: 'unavailable-503',
    query: [list('listCaseImportMappings', 'unavailable')],
    ready: 'app-error-pattern',
  },
  {
    screen: 'mapping',
    name: 'resolve-dialog',
    ready: '[data-testid="case-picker-option"]',
    open: (page) => openMapping(page, 1),
    widths: WIDE,
  },
  {
    screen: 'mapping',
    name: 'resolve-dialog-narrow',
    ready: '[role="dialog"] app-desktop-required-notice',
    open: (page) => openMapping(page, 1),
    widths: [390],
  },
  {
    screen: 'mapping',
    name: 'blocked-no-write-dialog',
    query: [list('listPermissions', 'settings-policy-readonly')],
    ready: '[data-testid="mapping-reason"]',
    open: (page) => openMapping(page, 1),
  },
  {
    screen: 'mapping',
    name: 'decided-dialog',
    query: ['?state=mapped'],
    ready: '[data-testid="mapping-decided"]',
    open: (page) => openMapping(page, 5),
  },
  {
    screen: 'mapping',
    name: 'dismiss-dialog',
    ready: '[data-testid="mapping-dismiss-confirm"]',
    open: async (page) => {
      await openMapping(page, 2);
      await page.locator('[data-testid="mapping-dismiss"]').click();
    },
    widths: WIDE,
  },
  {
    screen: 'mapping',
    name: 'step-done-notice',
    ready: '[data-testid="mapping-notice"]',
    open: bind,
    widths: WIDE,
  },
  refusedDecision('write-403', 'forbidden'),
  refusedDecision('write-409-conflict', 'conflict'),
  refusedDecision('write-422', 'case-not-found'),
  refusedDecision('write-404-gone', 'not-found'),
  refusedDecision('write-429', 'rate-limited'),
  refusedDecision('write-503', 'unavailable'),
];

async function open(page: Page, locale: (typeof LOCALES)[number], state: State): Promise<void> {
  const path = localePath(locale, `${CATALOG}${state.screen === 'mapping' ? '/mappings' : ''}`);
  await page.goto(withVariants(path, [...(state.query ?? [])]));
  await state.open?.(page);
  await expect(page.locator(state.ready).first()).toBeVisible({ timeout: 30_000 });
}

/** Visible text under 12px, anywhere the state renders. */
async function smallText(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const small: string[] = [];
    for (const root of document.querySelectorAll('main, .cdk-overlay-container')) {
      const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        const text = node.textContent?.trim();
        const parent = node.parentElement;
        if (!text || !parent || parent.getBoundingClientRect().width === 0) continue;
        const size = Number.parseFloat(getComputedStyle(parent).fontSize);
        if (size < 12) small.push(`${size}px "${text.slice(0, 40)}"`);
      }
    }
    return small;
  });
}

/** Sideways scroll of the page or of any open dialog. */
async function sidewaysScroll(page: Page): Promise<number> {
  const inDialogs = await page
    .locator(DIALOG)
    .evaluateAll((dialogs) =>
      Math.max(
        0,
        ...dialogs.flatMap((dialog) =>
          [dialog, ...dialog.querySelectorAll('.body')].map(
            (el) => el.scrollWidth - el.clientWidth,
          ),
        ),
      ),
    );
  return Math.max(await documentOverflow(page), inDialogs > 1 ? inDialogs : 0);
}

/** Visible primary actions of the top layer: the open dialog, else the page. */
async function primaryActions(page: Page): Promise<string[]> {
  const scope = (await page.locator(DIALOG).count())
    ? page.locator(DIALOG).last()
    : page.locator('main');
  return scope
    .locator('.spartan-button-variant-default:visible')
    .evaluateAll((buttons) => buttons.map((button) => button.textContent?.trim() ?? ''));
}

for (const state of STATES)
  for (const locale of LOCALES)
    for (const theme of THEMES)
      test(`${state.screen} ${state.name} fits (${locale}, ${theme})`, async ({ page }) => {
        test.setTimeout(150_000);
        page.setDefaultTimeout(15_000);
        await seedStoredTheme(page, theme);
        for (const width of state.widths ?? FIT_WIDTHS) {
          const at = `${state.screen} ${state.name} ${locale} ${theme} ${width}`;
          await page.setViewportSize(fitViewport(width));
          await open(page, locale, state);
          expect(await sidewaysScroll(page), `${at}: sideways scroll`).toBeLessThanOrEqual(0);
          expect(await smallText(page), `${at}: text under 12px`).toEqual([]);
          expect(await colourOnlyStatuses(page), `${at}: status by colour alone`).toEqual([]);
          expect((await primaryActions(page)).length, `${at}: primary actions`).toBeLessThanOrEqual(
            1,
          );
          await shot(page, shotName(state.screen, state.name, locale, theme, width));
          if (width === 1440 || width === 390) await expectNoA11yViolations(page, at);
          // Longer translations and 200 % text, on the reading layout each width gives.
          if (theme === 'light') {
            await inflateCopy(page);
            expect(await sidewaysScroll(page), `${at}: +40% copy`).toBeLessThanOrEqual(0);
            await open(page, locale, state);
            await enlargeText(page);
            expect(await sidewaysScroll(page), `${at}: 200% text`).toBeLessThanOrEqual(0);
          }
        }
      });

/** Tabs through the top layer and reports every stop that has no ring or is covered. */
async function focusProblems(page: Page, stops: number): Promise<string[]> {
  const problems: string[] = [];
  for (let step = 0; step < stops; step++) {
    await page.keyboard.press('Tab');
    const problem = await page.evaluate(() => {
      const node = document.activeElement;
      if (!(node instanceof HTMLElement) || node === document.body) return null;
      const name = node.outerHTML.slice(0, 120);
      const box = node.getBoundingClientRect();
      const top = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
      if (!top || !(node.contains(top) || top.contains(node))) return `covered: ${name}`;
      const style = getComputedStyle(node);
      return style.outlineStyle === 'none' && style.boxShadow === 'none'
        ? `no ring: ${name}`
        : null;
    });
    if (problem) problems.push(problem);
  }
  return problems;
}

const FOCUS_STATES = STATES.filter((state) =>
  [
    'default',
    'view-dialog',
    'edit-dialog',
    'resolve-dialog',
    'resolve-dialog-narrow',
    'dismiss-dialog',
  ].includes(state.name),
);

for (const state of FOCUS_STATES)
  // Writes are desktop-only, so a write state is walked at the wide width alone.
  for (const width of [1440, 390].filter((at) => (state.widths ?? FIT_WIDTHS).includes(at)))
    test(`${state.screen} ${state.name} keeps focus visible and uncovered at ${width}`, async ({
      page,
    }) => {
      await page.setViewportSize(fitViewport(width));
      await open(page, 'en', state);
      expect(await focusProblems(page, 30)).toEqual([]);
    });

for (const [status, variant] of [
  ['403', 'forbidden'],
  ['409', 'conflict'],
  ['412', 'precondition-failed'],
] as const)
  test(`an owner write refused with ${status} stays on screen with its request id`, async ({
    page,
  }) => {
    await page.setViewportSize(fitViewport(1440));
    await open(page, 'en', refusedWrite(`write-${status}`, variant));
    const refusal = page.locator('#catalog-record-error');
    await expect(refusal).toContainText('Request ID');
    await expect(refusal).toBeFocused();
    await expect(page.locator('[data-catalog-save]')).toBeDisabled();
    await page.locator('#catalog-record-title').click();
    await expect(refusal).toBeVisible();
  });

test('blocked mapping controls are natively disabled and described by the reason', async ({
  page,
}) => {
  await page.setViewportSize(fitViewport(1440));
  const state = STATES.find((s) => s.name === 'blocked-no-write-dialog');
  if (!state) throw new Error('Missing state');
  await open(page, 'en', state);
  for (const id of ['mapping-bind', 'mapping-dismiss']) {
    const control = page.locator(`[data-testid="${id}"]`);
    await expect(control).toBeDisabled();
    expect(await control.evaluate((node) => (node as HTMLButtonElement).disabled)).toBe(true);
    await expect(control).toHaveAccessibleDescription(/case:write/);
  }
});

for (const locale of LOCALES)
  test(`a mapping refusal stays visible when the controls collapse at 390 (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize(fitViewport(1440));
    await open(page, locale, refusedDecision('write-409', 'conflict'));
    await page.setViewportSize(fitViewport(390));
    await expect(page.locator('[data-testid="mapping-refusal"]')).toBeInViewport();
    expect(await sidewaysScroll(page)).toBeLessThanOrEqual(0);

    await page.locator('[data-testid="mapping-close"]').click();
    await page.goto(
      withVariants(localePath(locale, `${CATALOG}/mappings`), [
        list('listCaseImportMappings', 'unavailable'),
      ]),
    );
    await expect(page.locator('app-error-pattern')).toBeInViewport();
    await expect(page.locator('app-error-pattern button')).toBeVisible();
  });
