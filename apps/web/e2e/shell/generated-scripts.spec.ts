// The generated-scripts screen on the fixtures build (`dev/generated-scripts/...`, which mounts the
// product routes): every state with a screenshot, long lists and scripts scrolling in their own
// region, axe in both themes, the keyboard path to an approval and filters kept by history.
import { mkdirSync } from 'node:fs';

import { expect, test, type Locator, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  LOCALES,
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  waitForDialogAnimations,
  withVariants,
  type ShellLocale,
} from './support';

/** Screenshots are review material outside the tree; a CI run keeps them in its own output. */
const SHOTS = process.env['EVIDGATE_S810_SHOTS'] ?? 'test-results/s810-shots';
const WIDTHS = [1440, 900, 768, 390] as const;

const id = (suffix: string) => `018f0000-0000-7000-8000-00000000${suffix}`;
const SCRIPT = {
  unbound: id('a001'),
  ready: id('a002'),
  approved: id('a003'),
  active: id('a004'),
  flaky: id('a005'),
  mixed: id('a006'),
  retired: id('a007'),
  lintFailed: id('a008'),
  lintUnavailable: id('a009'),
  long: id('a00b'),
} as const;

const variant = (operation: string, name: string) => `?fixture.variant.${operation}=${name}`;

function address(locale: ShellLocale, script = '', ...variants: string[]): string {
  const base = localePath(
    locale,
    `/dev/generated-scripts/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`,
  );
  return withVariants(script === '' ? base : `${base}?script=${script}`, variants);
}

const listPage = (page: Page) => page.locator('app-script-list-page');
const dialog = (page: Page) => page.locator('[data-script-dialog]');

async function openList(page: Page, locale: ShellLocale, ...variants: string[]): Promise<Locator> {
  await page.goto(address(locale, '', ...variants));
  const list = listPage(page);
  await expect(list).not.toHaveAttribute('data-list-status', /idle|loading/);
  return list;
}

async function openScript(
  page: Page,
  locale: ShellLocale,
  script: string,
  ...variants: string[]
): Promise<Locator> {
  await page.goto(address(locale, script, ...variants));
  const view = dialog(page);
  await expect(view).toHaveAttribute('data-detail-status', 'ready');
  await expect(view.locator('[data-testability] [data-score]')).toBeVisible();
  await waitForDialogAnimations(page, '[data-script-dialog]');
  return view;
}

async function showSource(view: Locator): Promise<void> {
  await view.locator('[data-source-toggle]').click();
  await expect(view.locator('[data-source-text]')).toBeVisible();
  // Approve becomes enabled here; its colour transition must end before anything measures it.
  await waitForDialogAnimations(view.page(), '[data-script-dialog]');
}

async function approve(view: Locator, page: Page): Promise<void> {
  await showSource(view);
  await view.locator('[data-action="approve"]').click();
  await page.locator('[data-confirm-submit]').click();
}

async function shot(page: Page, name: string, fullPage = false): Promise<void> {
  mkdirSync(SHOTS, { recursive: true });
  await page.screenshot({ path: `${SHOTS}/${name}.png`, fullPage, animations: 'disabled' });
}

const pageOverflow = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

/** Every element that sticks out of the dialog without a scroll container of its own. */
const clippedInDialog = (view: Locator) =>
  view.evaluate((host) => {
    const right = host.getBoundingClientRect().right;
    const scrolls = (element: Element): boolean => {
      for (let at = element.parentElement; at && at !== host; at = at.parentElement) {
        if (/auto|scroll|hidden|clip/.test(getComputedStyle(at).overflowX)) return true;
      }
      return false;
    };
    return [...host.querySelectorAll('*')]
      .filter((element) => element.getBoundingClientRect().right > right + 1 && !scrolls(element))
      .map((element) => `${element.tagName} ${element.textContent?.trim().slice(0, 40) ?? ''}`)
      .slice(0, 5);
  });

/**
 * Text-only zoom to 200% that reaches what the zoom itself renders: doubled text turns a fitted
 * table into stacked records, so the pass repeats until no element is left at its normal size.
 * Each pass first restores what it doubled, inside one task, so that a new element inheriting its
 * size is not doubled twice. The element keeps its normal size in `data-text200`.
 */
async function doubleSettledText(page: Page): Promise<void> {
  for (let pass = 0; pass < 4; pass += 1) {
    const changed = await page.evaluate(() => {
      const all = [...document.body.querySelectorAll<HTMLElement | SVGElement>('*')];
      if (all.every((element) => element.hasAttribute('data-text200'))) return false;
      for (const element of all) {
        element.style.setProperty('transition', 'none', 'important');
        if (!element.hasAttribute('data-text200')) continue;
        element.style.removeProperty('font-size');
        element.style.removeProperty('line-height');
      }
      const natural = all.map((element) => {
        const style = getComputedStyle(element);
        return {
          element,
          size: Number.parseFloat(style.fontSize),
          line: Number.parseFloat(style.lineHeight),
        };
      });
      for (const { element, size, line } of natural) {
        element.setAttribute('data-text200', String(size));
        element.style.setProperty('font-size', `${size * 2}px`, 'important');
        if (!Number.isNaN(line))
          element.style.setProperty('line-height', `${line * 2}px`, 'important');
      }
      return true;
    });
    if (!changed) return;
    // Two frames: the table measures itself after the first and renders its new layout.
    await page.evaluate(
      () => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))),
    );
  }
  throw new Error('The layout did not settle at 200% text');
}

/** Every stacked record's field label is at twice its own normal size. */
async function expectDoubledRecordLabels(region: Locator): Promise<void> {
  const labels = region.locator('.eg-table-fact > dt');
  await expect(labels.first()).toBeVisible();
  const ratios = await labels.evaluateAll((elements) => [
    ...new Set(
      elements.map(
        (element) =>
          Number.parseFloat(getComputedStyle(element).fontSize) /
          Number(element.getAttribute('data-text200')),
      ),
    ),
  ]);
  expect(ratios).toEqual([2]);
}

/** The region, not the page, is what carries the rows that do not fit. */
async function expectOwnScroll(region: Locator, viewportHeight: number): Promise<void> {
  const box = await region.evaluate((element) => ({
    client: element.clientHeight,
    scroll: element.scrollHeight,
  }));
  expect(box.scroll).toBeGreaterThan(box.client);
  expect(box.client).toBeLessThanOrEqual(viewportHeight);
  await region.evaluate((element) => (element.scrollTop = element.scrollHeight));
  expect(await region.evaluate((element) => element.scrollTop)).toBeGreaterThan(0);
}

async function tabTo(page: Page, target: Locator): Promise<void> {
  await expect(target).toBeVisible();
  for (let presses = 0; presses < 120; presses += 1) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}

test.describe('list states', () => {
  test.use({ viewport: { width: 1440, height: 900 } });
  test.beforeEach(({ page }) => seedStoredTheme(page, 'light'));

  test('loading, then the rows with the project score', async ({ page }) => {
    await page.goto(address('en', '', '?fixture.latency=4000'));
    await expect(listPage(page)).toHaveAttribute('data-list-status', 'loading', {
      timeout: 30_000,
    });
    await shot(page, 'state-loading');
    await expect(listPage(page)).toHaveAttribute('data-list-status', 'ready', { timeout: 30_000 });
    await expect(listPage(page).locator('[data-testability] [data-score]')).toContainText('72');
    await expect(listPage(page).locator(`[data-row-id="${SCRIPT.ready}"]`)).toBeVisible();
  });

  test('empty', async ({ page }) => {
    const list = await openList(page, 'en', variant('listGeneratedScripts', 'empty'));
    await expect(list).toContainText('No generated scripts in this project');
    await shot(page, 'state-empty', true);
  });

  test('no match offers to clear the filters', async ({ page }) => {
    await page.goto(`${address('en')}?state=retired&revision=approved`);
    await expect(listPage(page)).toContainText('No matching scripts');
    await shot(page, 'state-no-match', true);
    await listPage(page).getByRole('button', { name: 'Clear filters' }).click();
    await expect(listPage(page).locator(`[data-row-id="${SCRIPT.ready}"]`)).toBeVisible();
  });

  test('401 sends an expired session to sign in', async ({ page }) => {
    await page.goto(address('en', '', variant('listGeneratedScripts', 'unauthorized')));
    await expect(page.getByText('Your session expired. Sign in again to continue.')).toBeVisible();
    await shot(page, 'state-401');
  });

  test('403 names authoring:read', async ({ page }) => {
    const list = await openList(page, 'en', variant('listGeneratedScripts', 'forbidden'));
    await expect(list.locator('[data-scripts-forbidden]')).toContainText('authoring:read');
    await expect(list.locator('app-data-table')).toHaveCount(0);
    await shot(page, 'state-403', true);
  });

  for (const [name, code] of [
    ['rate-limited', '429'],
    ['unavailable', '503'],
  ] as const) {
    test(`${code} shows the request id`, async ({ page }) => {
      const list = await openList(page, 'en', variant('listGeneratedScripts', name));
      await expect(list).toContainText(code);
      await expect(list).toContainText('Request id');
      await shot(page, `state-${code}`, true);
    });
  }

  for (const [name, variantName] of [
    ['score-null', 'no-evidence'],
    ['never-measured', 'never-measured'],
  ] as const) {
    test(`testability ${name}, on the list and in the dialog`, async ({ page }) => {
      const selected = variant('getProjectTestability', variantName);
      const list = await openList(page, 'en', selected);
      const header = list.locator('[data-testability]').first();
      await expect(header).toContainText('No score yet');
      await expect(header).toContainText('not a score of zero');
      await expect(header.locator('[data-never-measured]')).toHaveCount(
        name === 'never-measured' ? 1 : 0,
      );
      await expect(header).not.toContainText('/ 100');
      await shot(page, `state-${name}`, true);
      const view = await openScript(page, 'en', SCRIPT.active, selected);
      await expect(view.locator('[data-testability]')).toContainText('No score yet');
      await expect(view.locator('[data-testability]')).toContainText('not a score of zero');
      await shot(page, `state-${name}-dialog`);
    });
  }
});

test.describe('dialog states', () => {
  test.use({ viewport: { width: 1440, height: 2000 } });
  test.beforeEach(({ page }) => seedStoredTheme(page, 'light'));

  const states: readonly (readonly [string, string, readonly string[]])[] = [
    ['draft-unbound', SCRIPT.unbound, ['Draft', 'Unbound', 'No element matched']],
    ['active-one-build', SCRIPT.active, ['Active', 'Stable', 'a1b2c3d4']],
    ['flaky', SCRIPT.flaky, ['Flaky', 'Red', 'Not counted', 'did not come from CI']],
    ['mixed-builds', SCRIPT.mixed, ['Not enough runs', 'b2c3d4e5', 'c3d4e5f6', 'a1b2c3d4']],
    ['retired', SCRIPT.retired, ['Retired', 'Superseded', 'nothing to pull']],
    ['no-approved-revision', SCRIPT.ready, ['No approved revision yet', 'Lint passed']],
    ['approved-revision', SCRIPT.approved, ['An approved revision exists', 'scripts pull']],
    ['lint-failed', SCRIPT.lintFailed, ['Lint rejected']],
    [
      'lint-unavailable',
      SCRIPT.lintUnavailable,
      ['Lint unavailable', 'Missing lint is not a pass'],
    ],
  ];

  for (const [name, script, expected] of states) {
    test(name, async ({ page }) => {
      const view = await openScript(page, 'en', script);
      for (const text of expected) await expect(view).toContainText(text);
      const header = view.locator('[data-testability]');
      await expect(header).toContainText('72 / 100');
      await expect(header).toContainText('Measured');
      await shot(page, `state-${name}`);
    });
  }

  test('404 says the script was not found', async ({ page }) => {
    await page.goto(address('en', SCRIPT.ready, variant('getGeneratedScript', 'not-found')));
    await expect(dialog(page)).toContainText('Not found');
    await waitForDialogAnimations(page, '[data-script-dialog]');
    await shot(page, 'state-404');
  });

  test('412 keeps the script on screen and offers a reload', async ({ page }) => {
    const selected = variant('approveGeneratedScript', 'precondition-failed');
    const view = await openScript(page, 'en', SCRIPT.ready, selected);
    await approve(view, page);
    await expect(view.locator('[data-outcome="stale"]')).toContainText('Nothing was written');
    await expect(view.locator('[data-source-text]')).toBeVisible();
    await expect(view.locator('[data-outcome]')).toBeFocused();
    await shot(page, 'state-412');
  });

  for (const [reason, sentence] of [
    ['script-retired', 'The script is retired.'],
    ['unbound-steps', 'A step has no locator.'],
    ['lint-failed', 'The locator lint rejected the script.'],
    ['case-not-approved', 'The manual case version is not approved.'],
    ['idempotency-conflict', 'clashed with an earlier request'],
  ] as const) {
    test(`409 approve ${reason}`, async ({ page }) => {
      const selected = variant('approveGeneratedScript', reason);
      const view = await openScript(page, 'en', SCRIPT.ready, selected);
      await approve(view, page);
      await expect(view.locator('[data-outcome="refused"]')).toContainText(sentence);
      await expect(view.locator('[data-request-id]')).toBeVisible();
      await shot(page, `state-409-approve-${reason}`);
    });
  }

  for (const [reason, sentence] of [
    ['approval-missing', 'There is no approved revision.'],
    ['unbound-steps', 'A step has no locator.'],
    ['no-counted-runs', 'No run is counted yet.'],
    ['green-runs-missing', 'Needed: 3, found: 1.'],
    ['invalid-transition', 'cannot be activated'],
  ] as const) {
    test(`409 activate ${reason}`, async ({ page }) => {
      const selected = variant('activateGeneratedScript', reason);
      const view = await openScript(page, 'en', SCRIPT.ready, selected);
      await view.locator('[data-action="activate"]').click();
      await expect(view.locator('[data-outcome="refused"]')).toContainText(sentence);
      await shot(page, `state-409-activate-${reason}`);
    });
  }
});

test.describe('review shots', () => {
  for (const width of [1440, 390] as const) {
    for (const locale of LOCALES) {
      for (const theme of THEMES) {
        test(`${width} ${locale} ${theme}`, async ({ page }) => {
          await page.setViewportSize({ width, height: width === 390 ? 844 : 900 });
          await seedStoredTheme(page, theme);
          const list = await openList(page, locale);
          await expect(list.locator(`[data-row-id="${SCRIPT.ready}"]`)).toBeVisible();
          expect(await pageOverflow(page)).toBeLessThanOrEqual(0);
          await shot(page, `app-${width}-${locale}-${theme}`, true);
          const view = await openScript(page, locale, SCRIPT.flaky);
          await showSource(view);
          expect(await clippedInDialog(view)).toEqual([]);
          await shot(page, `app-${width}-${locale}-${theme}-drawer`);
          await view.locator('[data-source-text]').scrollIntoViewIfNeeded();
          await shot(page, `app-${width}-${locale}-${theme}-drawer-end`);
        });
      }
    }
  }
});

test.describe('100 rows and 200 steps', () => {
  for (const locale of LOCALES) {
    for (const width of WIDTHS) {
      test(`${locale} ${width}px scroll in their own regions, text 200% too`, async ({ page }) => {
        await page.setViewportSize({ width, height: 900 });
        const list = await openList(page, locale, variant('listGeneratedScripts', 'hundred'));
        await list.locator('app-data-table-pager [role="combobox"]').click();
        await page.getByRole('option', { name: '100', exact: true }).click();
        const rows = list.locator('[data-script-scroll]');
        await expect(rows.locator('[data-row-id]')).toHaveCount(100);
        await expectOwnScroll(rows, 900);
        expect(await pageOverflow(page)).toBeLessThanOrEqual(0);
        await doubleSettledText(page);
        await expectDoubledRecordLabels(rows);
        await expectOwnScroll(rows, 900);
        await expect.poll(() => pageOverflow(page)).toBeLessThanOrEqual(0);
        await rows.evaluate((element) => {
          element.scrollTop = 0;
          element.scrollIntoView();
        });
        await expect(rows.locator('[data-row-id]').first()).toBeInViewport();
        await shot(page, `long-list-${width}-${locale}-text200`);

        const view = await openScript(page, locale, SCRIPT.long);
        const steps = view.locator('[data-steps-scroll]');
        await expect(steps.locator('[data-row-id]')).toHaveCount(200);
        await expectOwnScroll(steps, 900);
        expect(await clippedInDialog(view)).toEqual([]);
        await doubleSettledText(page);
        await expectDoubledRecordLabels(steps);
        await expectOwnScroll(steps, 900);
        expect(await clippedInDialog(view)).toEqual([]);
        await expect.poll(() => pageOverflow(page)).toBeLessThanOrEqual(0);
        await steps.evaluate((element) => element.scrollIntoView());
        await shot(page, `long-steps-${width}-${locale}-text200`);
      });
    }
  }
});

test.describe('accessibility', () => {
  for (const theme of THEMES) {
    for (const locale of LOCALES) {
      test(`list, dialog and confirmations ${locale} ${theme}`, async ({ page }) => {
        await seedStoredTheme(page, theme);
        const list = await openList(page, locale);
        await expect(list.locator(`[data-row-id="${SCRIPT.ready}"]`)).toBeVisible();
        await expectNoA11yViolations(page, `list ${locale} ${theme}`);
        const view = await openScript(page, locale, SCRIPT.ready);
        await showSource(view);
        await expectNoA11yViolations(page, `dialog ${locale} ${theme}`);
        await view.locator('[data-action="approve"]').click();
        await waitForDialogAnimations(page, '[data-script-confirm]');
        await expectNoA11yViolations(page, `approve confirm ${locale} ${theme}`);
        const flaky = await openScript(page, locale, SCRIPT.flaky);
        await flaky.locator('[data-action="retire"]').click();
        await waitForDialogAnimations(page, '[data-script-confirm]');
        await expectNoA11yViolations(page, `retire confirm ${locale} ${theme}`);
      });
    }
  }
});

test.describe('keyboard only', () => {
  for (const locale of LOCALES) {
    test(`${locale}: list, open, read, approve, close, focus back on the row`, async ({ page }) => {
      await openList(page, locale);
      const opener = page.locator(`[data-script-return="view:${SCRIPT.ready}"]`);
      await tabTo(page, opener);
      await page.keyboard.press('Enter');
      const view = dialog(page);
      await expect(view).toHaveAttribute('data-detail-status', 'ready');
      await expect(page.locator('#script-dialog-title')).toBeFocused();
      await tabTo(page, view.locator('[data-source-toggle]'));
      await page.keyboard.press('Enter');
      await tabTo(page, view.locator('[data-source-text]'));
      await tabTo(page, view.locator('[data-action="approve"]'));
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-confirm-cancel]')).toBeFocused();
      await tabTo(page, page.locator('[data-confirm-submit]'));
      await page.keyboard.press('Enter');
      await expect(view.locator('[data-outcome="done"]')).toBeFocused();
      await tabTo(page, view.locator('[data-script-close]'));
      await page.keyboard.press('Enter');
      await expect(view).toHaveCount(0);
      await expect(opener).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(dialog(page)).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(dialog(page)).toHaveCount(0);
      await expect(opener).toBeFocused();
    });
  }
});

test('filters survive reload, Back and Forward', async ({ page }) => {
  const list = await openList(page, 'en');
  await list.locator('#script-filter-state').click();
  await page.getByRole('option', { name: 'Flaky', exact: true }).click();
  const flaky = list.locator(`[data-row-id="${SCRIPT.flaky}"]`);
  const ready = list.locator(`[data-row-id="${SCRIPT.ready}"]`);
  await expect(page).toHaveURL(/[?&]state=flaky/);
  await expect(flaky).toBeVisible();
  await expect(ready).toHaveCount(0);

  await page.reload();
  await expect(flaky).toBeVisible();
  await expect(ready).toHaveCount(0);
  await expect(list.locator('#script-filter-state')).toContainText('Flaky');

  await page.goBack();
  await expect(page).not.toHaveURL(/state=/);
  await expect(ready).toBeVisible();

  await page.goForward();
  await expect(page).toHaveURL(/[?&]state=flaky/);
  await expect(flaky).toBeVisible();
  await expect(ready).toHaveCount(0);
});
