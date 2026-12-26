// The generation screen in a real browser, over the fixtures build: both AI actions end to end,
// the keyboard path, stored hostile text, and the two ways a user could spend credits twice.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { FIXTURE_REQUEST_LOG } from '../../src/app/core/dev-fixtures/fixture-request-log';
import { requirementId } from '../../src/app/core/dev-fixtures/fixture-requirement-seed';
import {
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  withVariant,
  withVariants,
  type ShellLocale,
} from './support';

const BASE = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/generation`;
const RUN_PREFIX = '018f0000-0000-7000-8000-0000b742';
const RUNNING = `${RUN_PREFIX}1002`;
const FAILED = `${RUN_PREFIX}100d`;
const REVIEW = `${RUN_PREFIX}1007`;
const CASES = `${RUN_PREFIX}1009`;
const HOSTILE = `${RUN_PREFIX}100a`;
const HOSTILE_CASES = `${RUN_PREFIX}1011`;

const CHECKLIST_FLOW = [
  '?fixture.variant.createAuthoringGeneration=checklist-review',
  '?fixture.variant.listChecklistItems=checklist-review',
];
const CASE_FLOW = [
  '?fixture.variant.estimateAuthoringGeneration=cases-ready',
  '?fixture.variant.createAuthoringGeneration=cases-ready',
  '?fixture.variant.getManualCase=cases-ready',
  '?fixture.variant.acceptAuthoringGeneration=cases-ready',
];

function open(page: Page, locale: ShellLocale, variants: readonly string[] = []) {
  return page.goto(withVariants(localePath(locale, BASE), variants));
}

async function fillRequirement(page: Page): Promise<void> {
  await page.locator('textarea[name=requirement]').fill('Customers can pay an order by card.');
  await page.locator('app-generation-input-stage [role=combobox]').click();
  await page.getByRole('option').first().click();
}

/** From a filled input to the open confirmation dialog. */
async function reachConfirmation(page: Page): Promise<void> {
  await page.locator('[data-generation-analyse]').click();
  await page.locator('[data-generation-generate]').click();
  await expect(page.locator('[data-preflight-dialog]')).toBeVisible();
}

async function acceptAll(page: Page): Promise<void> {
  await page.locator('[data-select-all]').click();
  await page.locator('[data-accept]').click();
  await expect(page.locator('[data-accepted]')).toBeVisible();
}

async function createCalls(page: Page): Promise<number> {
  return page.evaluate(
    (key) =>
      (window[key] ?? []).filter(
        (record) =>
          record.method === 'POST' &&
          new URL(record.url, location.origin).pathname.endsWith('/authoring/generations'),
      ).length,
    FIXTURE_REQUEST_LOG,
  );
}

/** The `generation_id` of every checklist list the review asked for. */
async function listedGenerations(page: Page): Promise<readonly (string | null)[]> {
  const urls = await page.evaluate(
    (key) => (window[key] ?? []).map((record) => record.url),
    FIXTURE_REQUEST_LOG,
  );
  return urls
    .map((url) => new URL(url, page.url()))
    .filter((url) => url.pathname.endsWith('/authoring/checklist-items'))
    .map((url) => url.searchParams.get('generation_id'));
}

/** Tabs forward until the focused element matches, so the path is one a keyboard user has. */
async function tabTo(page: Page, selector: string): Promise<void> {
  for (let step = 0; step < 80; step += 1) {
    await page.keyboard.press('Tab');
    if (await page.evaluate((s) => document.activeElement?.matches(s) === true, selector)) return;
  }
  throw new Error(`Tab never reached ${selector}`);
}

for (const locale of ['vi', 'en'] as const) {
  test(`${locale}: checklist from requirement to accepted drafts`, async ({ page }) => {
    await open(page, locale, CHECKLIST_FLOW);
    await expect(page.locator('textarea[name=requirement]')).toBeVisible();
    await expectNoA11yViolations(page, `${locale} generation input`);
    await fillRequirement(page);
    await reachConfirmation(page);
    await expect(page.locator('[data-preflight-dialog] [data-estimate-cost]')).toHaveText(/\d/);
    await expectNoA11yViolations(page, `${locale} generation confirmation`);
    await page.locator('[data-preflight-confirm]').click();

    // The fixture run is already finished when first read; the progress stage is covered below.
    await expect(page.locator('[data-draft]')).toHaveCount(3);
    await expect(page).toHaveURL(new RegExp(`run=${REVIEW}`));
    await expect(page.locator('[data-review-boundary]')).toBeVisible();
    expect(await listedGenerations(page)).toContain(REVIEW);
    await expectNoA11yViolations(page, `${locale} generation review`);
    await acceptAll(page);
    await expectNoA11yViolations(page, `${locale} generation accepted`);
  });
}

test('a saved requirement becomes accepted drafts and shows them as its coverage', async ({
  page,
}) => {
  await page.goto(`${localePath('en', BASE)}?requirement=${requirementId(5)}`);
  await expect(page.locator('[data-picked-requirement]')).toContainText('refund an order');
  await expectNoA11yViolations(page, 'generation from a saved requirement');
  await page.locator('app-generation-input-stage [role=combobox]').click();
  await page.getByRole('option').first().click();
  await reachConfirmation(page);
  await page.locator('[data-preflight-confirm]').click();

  await expect(page.locator('[data-draft]')).toHaveCount(2);
  await acceptAll(page);
  await page.locator(`[data-requirement-pin="${requirementId(5)}"] a`).click();
  await page.getByRole('tab').last().click();
  await expect(page.locator('[data-coverage-item-no-cases]')).toBeVisible();
});

test('vi: test cases from applied items to accepted drafts', async ({ page }) => {
  await open(page, 'vi', CASE_FLOW);
  await page.locator('[data-stage-tab]').last().click();
  await expect(page.locator('[data-request-estimate]')).toBeDisabled();
  await page.locator('[data-item] [role=checkbox]').first().click();
  await page.locator('[data-request-estimate]').click();
  await page.locator('[data-generation-generate]').click();
  await page.locator('[data-preflight-confirm]').click();

  await expect(page.locator('[data-draft]')).toHaveCount(2);
  await expect(page).toHaveURL(new RegExp(`run=${CASES}`));
  await expectNoA11yViolations(page, 'vi generated cases');
  await acceptAll(page);
});

test('the light theme passes axe on the review stage', async ({ page }) => {
  await seedStoredTheme(page, 'light');
  await open(page, 'vi', [`?run=${REVIEW}`, CHECKLIST_FLOW[1]!]);
  await expect(page.locator('[data-draft]')).toHaveCount(3);
  await expectNoA11yViolations(page, 'vi light generation review');
});

test('the checklist flow works with the keyboard alone', async ({ page }) => {
  await open(page, 'vi', CHECKLIST_FLOW);
  await expect(page.locator('textarea[name=requirement]')).toBeVisible();
  await tabTo(page, 'textarea[name=requirement]');
  await page.keyboard.type('Customers can pay an order by card.');
  await tabTo(page, 'app-generation-input-stage [role=combobox]');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option').first()).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option')).toHaveCount(0);
  await expect(page.locator('app-generation-input-stage [role=combobox]')).toBeFocused();
  await tabTo(page, '[data-generation-analyse]');
  await page.keyboard.press('Enter');

  const generate = page.locator('[data-generation-generate]');
  await expect(generate).toBeEnabled();
  await tabTo(page, '[data-generation-generate]');
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-preflight-cancel]')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(generate).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-preflight-dialog]')).toBeVisible();
  await tabTo(page, '[data-preflight-confirm]');
  await page.keyboard.press('Enter');

  await expect(page.locator('[data-draft]')).toHaveCount(3);
  await tabTo(page, '[data-select-all]');
  await page.keyboard.press('Enter');
  await tabTo(page, '[data-accept]');
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-accepted]')).toBeVisible();
});

test('stored hostile text stays text and never widens a 390px page', async ({ page }) => {
  const dialogs: string[] = [];
  page.on('dialog', (dialog) => {
    dialogs.push(dialog.message());
    void dialog.dismiss();
  });
  await page.setViewportSize({ width: 390, height: 844 });
  const cases = [
    [`?run=${HOSTILE}`, '?fixture.variant.listChecklistItems=hostile-text'],
    [`?run=${HOSTILE_CASES}`, '?fixture.variant.getManualCase=hostile-text'],
  ];
  for (const variants of cases) {
    await open(page, 'vi', variants);
    await expect(page.locator('[data-draft]').first()).toBeVisible();
    await expect(
      page.locator('#main-content').locator('img, script, iframe, a[href^="javascript:" i]'),
    ).toHaveCount(0);
    // The shell swaps layouts after a resize, so the width settles a moment later.
    await expect
      .poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      .toBe(true);
  }
  expect(dialogs).toEqual([]);
});

test('reloading during a run keeps the run and starts no second one', async ({ page }) => {
  await page.goto(
    withVariant(localePath('vi', BASE), '?fixture.variant.createAuthoringGeneration=running'),
  );
  await fillRequirement(page);
  await reachConfirmation(page);
  await page.locator('[data-preflight-confirm]').click();
  await expect(page).toHaveURL(new RegExp(`run=${RUNNING}`));
  await expect(page.locator('[data-run-state]')).toBeVisible();
  await expect(page.locator('[data-step]')).toHaveCount(4);
  await expectNoA11yViolations(page, 'vi generation progress');

  await page.reload();
  await expect(page).toHaveURL(new RegExp(`run=${RUNNING}`));
  await expect(page.locator('[data-run-state]')).toBeVisible();
  await expect(page.locator('[data-generation-cancel]')).toBeVisible();
  expect(await createCalls(page)).toBe(0);
});

test('a double click on confirm creates one run', async ({ page }) => {
  await open(page, 'vi', CHECKLIST_FLOW);
  await fillRequirement(page);
  await reachConfirmation(page);
  await page.locator('[data-preflight-confirm]').dblclick();
  await expect(page.locator('[data-draft]')).toHaveCount(3);
  expect(await createCalls(page)).toBe(1);
});

test('a run state is an icon and words, never colour alone', async ({ page }) => {
  await open(page, 'vi', [`?run=${RUNNING}`]);
  const steps = page.locator('[data-step]');
  await expect(steps).toHaveCount(4);
  for (const step of await steps.all()) {
    await expect(step.locator('hlm-icon')).toHaveCount(1);
    await expect(step).toContainText(/\p{L}+/u);
  }
  await open(page, 'vi', [`?run=${FAILED}`]);
  const outcome = page.locator('[data-generation-outcome]');
  await expect(outcome.locator('hlm-icon')).toHaveCount(1);
  await expect(outcome.locator('[data-outcome-sentence]')).toContainText(/\p{L}+/u);
});

test('closing the cancel question returns focus to its button', async ({ page }) => {
  await open(page, 'vi', [`?run=${RUNNING}`]);
  const cancel = page.locator('[data-generation-cancel]');
  await cancel.focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-cancel-keep]')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page.locator('[data-cancel-dialog]')).toHaveCount(0);
  await expect(cancel).toBeFocused();
});

test('a withheld generation keeps its action, disabled and explained', async ({ page }) => {
  await open(page, 'vi', ['?fixture.variant.estimateAuthoringGeneration=opt-in-off']);
  await fillRequirement(page);
  await page.locator('[data-generation-analyse]').click();
  const action = page.locator('[data-generation-unavailable-action]');
  await expect(action).toBeDisabled();
  await expect(action).toHaveAccessibleDescription(/\p{L}+/u);
  await expect(page.locator('[data-generation-blocked] hlm-icon')).toHaveCount(1);
  await expectNoA11yViolations(page, 'vi generation blocked');
});

const FILLED: readonly (readonly [string, readonly string[]])[] = [
  ['input', []],
  ['run', [`?run=${RUNNING}`]],
  ['review', [`?run=${REVIEW}`, CHECKLIST_FLOW[1]!]],
  ['cases', [`?run=${CASES}`, ...CASE_FLOW, '?fixture.variant.listChecklistItems=cases-ready']],
];

for (const width of [1280, 768]) {
  test(`dense case rows at ${width}px cut no mark`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await open(page, 'vi', [`?run=${CASES}`, ...CASE_FLOW]);
    const rows = page.locator('[data-draft]');
    await expect(rows.first()).toBeVisible();
    const cut = await rows
      .locator('.status-pill__label')
      .evaluateAll((labels) =>
        labels.filter((label) => label.scrollWidth > label.clientWidth).map((l) => l.textContent),
      );
    expect(cut).toEqual([]);
    const row = rows.first();
    const identity = (await row.locator('[data-draft-identity]').boundingBox())!;
    const precondition = (await row.locator('[data-draft-identity] + div').boundingBox())!;
    if (width === 1280) expect(precondition.x).toBeGreaterThanOrEqual(identity.x + identity.width);
    else expect(precondition.y).toBeGreaterThanOrEqual(identity.y + identity.height);
  });
}

test('the summary card draws one edge above and below its figures', async ({ page }) => {
  await open(page, 'vi');
  const card = page.locator('[data-generation-summary]');
  await expect(card).toBeVisible();
  // Each rule of the strip must lie outside the area the card shows, leaving only the card edge.
  const shown = await card.evaluate((element) => {
    const strip = element.querySelector('dl')!;
    const outer = element.getBoundingClientRect();
    const inner = strip.getBoundingClientRect();
    const rules = getComputedStyle(strip);
    return [
      inner.top + parseFloat(rules.borderTopWidth) - (outer.top + element.clientTop),
      outer.top +
        element.clientTop +
        element.clientHeight -
        (inner.bottom - parseFloat(rules.borderBottomWidth)),
    ];
  });
  for (const gap of shown) expect(gap).toBeLessThanOrEqual(0.5);
});

test('the title tile, the figure icons and the input card rules are drawn', async ({ page }) => {
  await open(page, 'en');
  await expect(page.locator('[data-generation-title-icon] svg')).toBeVisible();
  await expect(page.locator('[data-summary-figure] app-shell-icon svg')).toHaveCount(4);
  for (const icon of await page.locator('[data-summary-figure] app-shell-icon svg').all()) {
    await expect(icon).toBeVisible();
  }
  for (const title of ['#generation-input-title', '#generation-attachment-title']) {
    await expect(page.locator(title).locator('..')).toHaveCSS('border-bottom-width', '1px');
  }
});

test('a usage reader sees the balance with its monthly ceiling', async ({ page }) => {
  await open(page, 'en', ['?fixture.variant.listPermissions=authoring-usage-read']);
  await expect(page.locator('[data-generation-summary]')).toContainText(
    /1240\s*Monthly ceiling 2000\s· 2026-12/,
  );
});

for (const width of [1440, 900, 768, 390]) {
  test(`no sideways scroll at ${width}px in the longer language`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    for (const [name, variants] of FILLED) {
      await open(page, 'vi', variants);
      await expect(page.locator('[data-generation-summary]')).toBeVisible();
      await expect(
        page.locator('[data-run-state], [data-draft], textarea[name=requirement]').first(),
      ).toBeVisible();
      await expect
        .poll(() => page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth), {
          message: name,
        })
        .toBeLessThanOrEqual(0);
    }
  });
}
