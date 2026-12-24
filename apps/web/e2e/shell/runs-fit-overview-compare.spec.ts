// Fit proof of the project overview and of onboarding step 4, the report comparison, in real
// Chromium against the FIXTURES build: every state a fixture reaches, axe with colour contrast on,
// no sideways document scroll, status stated in words, and no token or signed address kept.
import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import { CREATED_PROJECT, onboardingPath, seedQueryWith } from './onboarding-support';
import {
  captureConsole,
  colourOnlyStatuses,
  documentOverflow,
  enlargeText,
  expectNoSecretShapes,
  FIT_WIDTHS,
  fitViewport,
  inflateCopy,
  shot,
  shotName,
} from './runs-fit.support';
import {
  LOCALES,
  overviewPath,
  seedStoredTheme,
  THEMES,
  waitForDialogAnimations,
  withVariant,
  withVariants,
  type ShellLocale,
} from './support';

const DASHBOARD = 'fixture.variant.listPermissions=dashboard';
const set = (operation: string, variant: string) => `fixture.variant.${operation}=${variant}`;
const credit = (variant: string) => set('getAiCredit', variant);
const DASHBOARD_READS = [
  'listRuns',
  'listProjectWaivers',
  'listQuarantineEntries',
  'listAuthoringTree',
  'listManualCases',
  'listAuthoringChanges',
  'getUsageSummary',
  'listAudit',
];
const every = (variant: string) => DASHBOARD_READS.map((operation) => set(operation, variant));

interface State {
  readonly name: string;
  readonly open: (page: Page, locale: ShellLocale) => Promise<void>;
}

async function settledOverview(page: Page): Promise<void> {
  await expect(page.locator('app-project-overview h1')).toBeVisible();
  await expect(page.locator('app-project-overview [aria-busy="true"]')).toHaveCount(0);
  await page.evaluate(() => document.fonts.ready);
}

function overviewState(name: string, extra: readonly string[], ready: string): State {
  return {
    name,
    async open(page, locale) {
      await page.goto(withVariants(overviewPath(locale), [DASHBOARD, ...extra]));
      await settledOverview(page);
      await expect(page.locator(ready).first()).toBeVisible();
    },
  };
}

const CREDIT_ERROR = '[data-dashboard-credit] app-error-pattern';
const OVERVIEW: readonly State[] = [
  overviewState('filled', [], '[data-dashboard-credit] meter'),
  overviewState(
    'empty',
    [...every('dashboard-empty'), credit('no-account')],
    '[data-dashboard-recent] app-empty-pattern',
  ),
  overviewState(
    'error',
    [...every('dashboard-error'), credit('unavailable')],
    '[data-dashboard-recent] app-error-pattern',
  ),
  {
    name: 'limited',
    async open(page, locale) {
      await page.goto(
        withVariant(overviewPath(locale), set('listPermissions', 'dashboard-limited')),
      );
      await settledOverview(page);
      await expect(page.locator('app-project-overview app-empty-pattern')).toBeVisible();
    },
  },
  overviewState('credit-404', [credit('not-found')], CREDIT_ERROR),
  overviewState('credit-429', [credit('rate-limited')], CREDIT_ERROR),
  overviewState('credit-error', [credit('unavailable')], CREDIT_ERROR),
  overviewState('credit-no-account', [credit('no-account')], '[data-dashboard-credit]'),
  overviewState('credit-unmetered', [credit('unmetered')], '[data-dashboard-credit]'),
];

const RUN = 'onboarding-run-complete';
const list = (variant: string) => set('listRunReports', variant);
const detail = (variant: string) => set('getReportComparison', variant);
const ARTIFACTS = set('listPermissions', 'onboarding-artifacts');

function compareState(name: string, extra: readonly string[], ready: string): State {
  return {
    name,
    async open(page, locale) {
      await page.goto(
        withVariant(onboardingPath(locale, CREATED_PROJECT), seedQueryWith(RUN, extra)),
      );
      await expect(page.getByTestId(ready)).toBeVisible();
      await expect(page.getByTestId('onboarding-report-compare')).toBeVisible();
      await page.evaluate(() => document.fonts.ready);
    },
  };
}

const COMPARE: readonly State[] = [
  compareState('filled', [ARTIFACTS], 'onboarding-compare-cases'),
  compareState('partial', [ARTIFACTS, detail('partial')], 'onboarding-compare-verdict'),
  compareState('no-permission', [], 'onboarding-compare-download-reason'),
  compareState('empty', [list('empty')], 'onboarding-compare-checking'),
  compareState('many', [ARTIFACTS, list('many')], 'onboarding-compare-more-reports'),
  compareState('large', [ARTIFACTS, detail('large')], 'onboarding-compare-cases'),
  compareState('malformed', [detail('malformed')], 'onboarding-compare-reason'),
  compareState('unsupported', [detail('unsupported')], 'onboarding-compare-reason'),
  compareState('hostile', [list('hostile'), detail('hostile')], 'onboarding-compare-cases'),
  compareState('forbidden', [list('forbidden')], 'onboarding-compare-failure'),
  compareState('not-found', [list('not-found')], 'onboarding-compare-failure'),
  compareState('rate-limited', [list('rate-limited')], 'onboarding-compare-failure'),
  compareState('unavailable', [list('unavailable')], 'onboarding-compare-failure'),
  {
    name: 'download-refused',
    async open(page, locale) {
      const extra = [ARTIFACTS, set('getArtifactDownloadUrl', 'sensitivity-forbidden')];
      await compareState('filled', extra, 'onboarding-compare-cases').open(page, locale);
      await page.getByTestId('onboarding-compare-download').click();
      await expect(page.getByTestId('onboarding-compare-download-error')).toBeVisible();
    },
  },
];

/**
 * The trend's bar segments are chart marks hidden from assistive technology, not statuses: each
 * carries a pattern beside its colour, and the legend and the table name the counts in words.
 */
async function expectStatusInWords(page: Page): Promise<void> {
  const offenders = await colourOnlyStatuses(page);
  expect(offenders.filter((line) => !line.includes(' data-segment='))).toEqual([]);
  await expect(page.locator('main [data-segment]:not([data-pattern])')).toHaveCount(0);
}

const SCREENS = [
  { id: 'overview', states: OVERVIEW },
  { id: 'compare', states: COMPARE },
] as const;

for (const screen of SCREENS) {
  test.describe(`${screen.id} fit`, () => {
    for (const state of screen.states) {
      test(`${state.name} is readable, accessible and keeps no secret`, async ({ page }) => {
        const consoleLines = captureConsole(page);
        await page.setViewportSize(fitViewport(1440));
        await seedStoredTheme(page, 'light');
        await state.open(page, 'en');
        await shot(page, shotName(screen.id, state.name, 'en', 'light', 1440));
        await expectNoA11yViolations(page, `${screen.id} ${state.name}`);
        await expectStatusInWords(page);
        expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
        await expectNoSecretShapes(page, consoleLines);
      });
    }

    const filled = screen.states[0];
    if (!filled) throw new Error('The first state of a screen is its filled state.');

    for (const locale of LOCALES) {
      for (const theme of THEMES) {
        for (const width of [1440, 390]) {
          test(`filled ${locale} ${theme} ${width}px`, async ({ page }) => {
            await page.setViewportSize(fitViewport(width));
            await seedStoredTheme(page, theme);
            await filled.open(page, locale);
            await shot(page, shotName(screen.id, 'filled', locale, theme, width));
            await expectNoA11yViolations(page, `${screen.id} ${locale} ${theme} ${width}`);
            await expectStatusInWords(page);
          });
        }
      }

      for (const width of FIT_WIDTHS) {
        test(`no sideways scroll ${locale} ${width}px, also with longer and larger copy`, async ({
          page,
        }) => {
          await page.setViewportSize(fitViewport(width));
          for (const state of screen.states) {
            await state.open(page, locale);
            expect(await documentOverflow(page), `${state.name} as shipped`).toBeLessThanOrEqual(0);
            await inflateCopy(page);
            expect(await documentOverflow(page), `${state.name} +40 %`).toBeLessThanOrEqual(0);
            await enlargeText(page);
            expect(await documentOverflow(page), `${state.name} 200 %`).toBeLessThanOrEqual(0);
          }
        });
      }
    }
  });
}

test('overview loading says so in every section and shows no decision', async ({ page }) => {
  await page.setViewportSize(fitViewport(1440));
  await page.goto(withVariants(overviewPath('en'), [DASHBOARD, 'fixture.latency=2500']));
  const busy = page.locator('app-project-overview [aria-busy="true"]');
  await expect(busy.first()).toBeVisible({ timeout: 15_000 });
  await shot(page, shotName('overview', 'loading', 'en', 'light', 1440));
  await expect(page.locator('app-project-overview app-decision-chip')).toHaveCount(0);
});

test('report comparison loading says so', async ({ page }) => {
  await page.setViewportSize(fitViewport(1440));
  await page.goto(
    withVariant(
      onboardingPath('en', CREATED_PROJECT),
      seedQueryWith(RUN, [ARTIFACTS, 'fixture.latency=1500']),
    ),
  );
  const step = page.getByTestId('onboarding-report-compare');
  await expect(step.locator('app-loading-pattern').first()).toBeVisible({ timeout: 20_000 });
  await shot(page, shotName('compare', 'loading', 'en', 'light', 1440));
});

test('overview dialogs hold the added facts and pass the scan', async ({ page }) => {
  await page.setViewportSize(fitViewport(1440));
  await seedStoredTheme(page, 'light');
  await page.goto(withVariant(overviewPath('en'), DASHBOARD));
  await settledOverview(page);
  // The oldest of the five newest runs still collects: no completeness and no decision yet.
  await page.locator('[data-dashboard-run-view]').first().click();
  const dialog = page.locator('[data-dashboard-run-dialog]');
  await expect(dialog.locator('[data-dashboard-run-completeness]')).toContainText('Unavailable');
  await expect(dialog).toContainText('Not evaluated');
  await expect(dialog).not.toContainText(/\bPASS\b/);
  // Run screens are not open in this build, so the dialog offers no link to them.
  await expect(dialog.locator('[data-dashboard-run-inspect]')).toHaveCount(0);
  await waitForDialogAnimations(page, '[data-dashboard-run-dialog]');
  await expectNoA11yViolations(page, 'overview run dialog');
  await shot(page, shotName('overview', 'run-dialog', 'en', 'light', 1440));
  await page.keyboard.press('Escape');
  await page.locator('[data-dashboard-activity] tbody button').first().click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await shot(page, shotName('overview', 'activity-dialog', 'en', 'light', 1440));
  await expectNoA11yViolations(page, 'overview activity dialog');
});

test('overview longest names wrap instead of scrolling the page', async ({ page }) => {
  await page.setViewportSize(fitViewport(390));
  await page.goto(withVariant(overviewPath('vi'), DASHBOARD));
  await settledOverview(page);
  const longest = 'Thanh-toán-'.repeat(30);
  for (const selector of ['[data-dashboard-tree] dt bdi', '[data-dashboard-recent] bdi']) {
    const target = page.locator(selector).first();
    await expect(target).toBeVisible();
    await target.evaluate((element, text) => (element.textContent = text), longest);
  }
  expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
  await shot(page, shotName('overview', 'long-names', 'vi', 'light', 390));
});
