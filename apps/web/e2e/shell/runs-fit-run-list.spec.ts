// Proof that the run list, its filters and the create-run dialog fit at the widths, themes, languages
// and text sizes the claim names, in every state the fixtures build can answer.
import { expect, test, type Page } from '@playwright/test';

import createdRun from '../../../../fixtures/web-api/run-create/input.json';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { latencyToggle } from './onboarding-support';
import { openRunFilters, RUN_RECORDS } from './run-list.support';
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
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  withVariants,
  type ShellLocale,
} from './support';

const MANIFEST = '018f0000-0000-7000-8000-000000000041';
const PARENT = '018f0000-0000-7000-8000-000000000071';
const INCOMPLETE_RUN = '018f0000-0000-7000-8000-000000000074';
const WRITER = '?fixture.variant.listPermissions=run-actions';
const READER = '?fixture.variant.listPermissions=settings-policy-readonly';

function address(
  locale: ShellLocale,
  listRuns: string,
  { grant = WRITER, extra = [] }: { grant?: string; extra?: string[] } = {},
): string {
  return withVariants(
    localePath(locale, `/dev/run-list/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`),
    [grant, `?fixture.variant.listRuns=${listRuns}`, ...extra],
  );
}

async function settled(page: Page, status: 'ready' | 'error' = 'ready'): Promise<void> {
  await expect(page.locator('app-run-list-page')).toHaveAttribute('data-run-list-status', status);
  await expect(page.locator('#main-content h1')).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
}

async function openFilled(page: Page, locale: ShellLocale): Promise<void> {
  await page.goto(address(locale, 'runs'));
  await settled(page);
  await expect(page.locator(RUN_RECORDS).first()).toBeVisible();
}

/** One shot of the state the page is in, with axe and the sideways-scroll rule on it. */
async function prove(page: Page, state: string): Promise<void> {
  await expectNoA11yViolations(page, `run list ${state}`);
  expect(await documentOverflow(page), `${state}: sideways scroll`).toBeLessThanOrEqual(0);
  expect(await colourOnlyStatuses(page), `${state}: status by colour alone`).toEqual([]);
  await shot(page, shotName('run-list', state, 'en', 'light', 1440));
}

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    test(`the filled register fits at 1440 and 390 (${locale}, ${theme})`, async ({ page }) => {
      const consoleLines = captureConsole(page);
      await seedStoredTheme(page, theme);
      for (const width of [1440, 390]) {
        await page.setViewportSize(fitViewport(width));
        await openFilled(page, locale);
        await expectNoA11yViolations(page, `run list ${locale}/${theme}/${width}`);
        expect(await colourOnlyStatuses(page)).toEqual([]);
        await shot(page, shotName('run-list', 'default', locale, theme, width));
        await openRunFilters(page);
        await expectNoA11yViolations(page, `run list filters ${locale}/${theme}/${width}`);
        expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
        await shot(page, shotName('run-list', 'filters', locale, theme, width));
      }
      await expectNoSecretShapes(page, consoleLines);
    });
  }

  test(`no sideways scroll with longer copy and 200 % text (${locale})`, async ({ page }) => {
    for (const width of FIT_WIDTHS) {
      await page.setViewportSize(fitViewport(width));
      await openFilled(page, locale);
      expect(await documentOverflow(page), `${width}: as served`).toBeLessThanOrEqual(0);
      await inflateCopy(page);
      expect(await documentOverflow(page), `${width}: copy +40 %`).toBeLessThanOrEqual(0);
      await shot(page, shotName('run-list', 'longer-copy', locale, 'light', width));
      await openFilled(page, locale);
      await enlargeText(page);
      expect(await documentOverflow(page), `${width}: text 200 %`).toBeLessThanOrEqual(0);
      await shot(page, shotName('run-list', 'text-200', locale, 'light', width));
      await openRunFilters(page);
      expect(await documentOverflow(page), `${width}: filters 200 %`).toBeLessThanOrEqual(0);
      // Creating a run is a desktop action: below 768 the header says so and offers no button.
      if (width >= 768) {
        await page.keyboard.press('Escape');
        await page.locator('[data-run-create-trigger]').click();
        await expect(page.locator('[data-run-create-dialog]')).toBeVisible();
        expect(await documentOverflow(page), `${width}: dialog 200 %`).toBeLessThanOrEqual(0);
      } else {
        await expect(page.locator('[data-run-create-trigger]')).toHaveCount(0);
      }
    }
  });
}

test('the evidence badge of a run without a completeness value is not clipped (vi, 1280)', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await openFilled(page, 'vi');
  const badges = page.locator('app-run-list-table app-evidence-badge [hlmBadge]');
  await expect(badges.filter({ hasText: /^\s*Chưa có\s*$/ }).first()).toBeVisible();
  const clipped = await badges.evaluateAll((all) =>
    all.flatMap((badge) => {
      const cell = badge.closest('td')?.getBoundingClientRect();
      const box = badge.getBoundingClientRect();
      const cut = badge.scrollWidth > badge.clientWidth + 1;
      return cut || !cell || box.right > cell.right + 0.5 ? [badge.textContent?.trim()] : [];
    }),
  );
  expect(clipped).toEqual([]);
});

test('rerun scope and parent run are stated in words', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await openFilled(page, 'en');
  const row = page.locator(`${RUN_RECORDS}[data-row-id="${INCOMPLETE_RUN}"]`);
  await expect(row.locator('[data-run-rerun-scope]')).toHaveText('Full rerun');
  await expect(row.locator('[data-run-parent]')).toContainText(`Parent run ${PARENT}`);
});

test('every list state the fixtures answer is stated in words', async ({ page }) => {
  test.slow();
  const consoleLines = captureConsole(page);
  await page.setViewportSize({ width: 1440, height: 1000 });

  await page.goto(address('en', 'runs', { extra: [`?${latencyToggle(4000)}`] }));
  // The session and grant reads are delayed by the same toggle before the list page mounts.
  await expect(page.locator('app-run-list-page')).toHaveAttribute(
    'data-run-list-status',
    'loading',
    {
      timeout: 30_000,
    },
  );
  await shot(page, shotName('run-list', 'loading', 'en', 'light', 1440));

  await page.goto(address('en', 'empty'));
  await settled(page);
  await expect(page.locator('app-request-state').getByRole('button')).toHaveText('Create run');
  await prove(page, 'empty');

  await page.goto(address('en', 'empty', { grant: READER }));
  await settled(page);
  await expect(page.locator('app-request-state').getByRole('button')).toHaveCount(0);
  await expect(page.locator('[data-run-create-trigger]')).toBeDisabled();
  await expect(page.locator('#run-create-permission')).toBeVisible();
  await prove(page, 'viewer');

  await page.goto(`${address('en', 'empty')}&state=running`);
  await settled(page);
  await expect(page.locator(RUN_RECORDS)).toHaveCount(0);
  await prove(page, 'nomatch');

  await page.goto(`${address('en', 'nomatch-pages')}&scope=rerun`);
  await settled(page);
  await expect(page.locator('[data-run-loaded-count]')).toBeVisible();
  await prove(page, 'nomatch-page');

  await page.goto(`${address('en', 'runs')}&state=canceled`);
  await settled(page);
  await prove(page, 'state-filtered');

  await page.goto(`${address('en', 'runs')}&completeness=incomplete&rerunScope=full`);
  await settled(page);
  await expect(page.locator('[data-filter-clear]')).toBeVisible();
  await openRunFilters(page);
  await expect(page.locator('#run-completeness')).toContainText('Incomplete');
  await expect(page.locator('#run-rerun-scope')).toContainText('Full rerun');
  await prove(page, 'applied-filters');

  // The shared state component names the request only for a failure that can be reported or retried;
  // a refusal (403, 404) says what to do and nothing about the project.
  for (const [variant, state, words] of [
    ['unavailable', 'error', /Request id\s+018f0000-0000-7000-8000-000000000e17/],
    ['forbidden', '403', /Not authorized/],
    ['not-found', '404', /Not found/],
    ['rate-limited', '429', /Rate limited[\s\S]*Request id\s+018f0000-0000-7000-8000-000000000f29/],
  ] as const) {
    await page.goto(address('en', variant));
    await settled(page, 'error');
    await expect(page.locator('app-request-state')).toContainText(words, { useInnerText: true });
    await expect(page.locator(RUN_RECORDS)).toHaveCount(0);
    await prove(page, state);
  }
  await expectNoSecretShapes(page, consoleLines);
});

test('an expired session is not shown as a list', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto(address('en', 'unauthenticated'));
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in to Evidgate' })).toBeVisible();
  await expect(page.getByText('Your session expired.')).toBeVisible();
  await expect(page.locator(RUN_RECORDS)).toHaveCount(0);
  await prove(page, '401');
});

test('the row inspection dialog fits', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await openFilled(page, 'en');
  await page.getByRole('button', { name: `View ${INCOMPLETE_RUN}`, exact: true }).click();
  await expect(page.getByRole('dialog')).toContainText(INCOMPLETE_RUN);
  await prove(page, 'inspect');
});

test('every create-run dialog state is stated in words', async ({ page }) => {
  test.slow();
  const consoleLines = captureConsole(page);
  await page.setViewportSize({ width: 1440, height: 1000 });
  const dialog = page.locator('[data-run-create-dialog]');
  async function open(createRun: string): Promise<void> {
    await page.goto(address('en', 'runs', { extra: [`?fixture.variant.createRun=${createRun}`] }));
    await settled(page);
    await page.locator('[data-run-create-trigger]').click();
    await expect(dialog).toBeVisible();
  }
  async function submit(): Promise<void> {
    await dialog.locator('#run-create-manifestId').fill(MANIFEST);
    await dialog.locator('[data-run-create-submit]').click();
  }

  await open('ok');
  await prove(page, 'create-open');
  await dialog.locator('[data-run-create-ref] > summary').click();
  await prove(page, 'create-ref');

  await open('ok');
  await submit();
  await expect(dialog).toHaveCount(0);
  await expect(page).toHaveURL(new RegExp(createdRun.body.run_id));
  await expect(page.locator('app-run-detail-page')).toHaveAttribute(
    'data-run-detail-status',
    'ready',
  );
  await shot(page, shotName('run-list', 'create-accepted', 'en', 'light', 1440));

  await open('slow');
  await submit();
  await expect(dialog.locator('form')).toHaveAttribute('aria-busy', 'true');
  await shot(page, shotName('run-list', 'create-submitting', 'en', 'light', 1440));

  for (const [createRun, state] of [
    ['conflict', 'create-409'],
    ['forbidden', 'create-403'],
    ['not-found', 'create-404'],
    ['too-large', 'create-413'],
    ['rate-limited', 'create-429'],
  ] as const) {
    await open(createRun);
    await submit();
    await expect(dialog.locator('[data-run-create-error]')).toBeVisible();
    await prove(page, state);
  }
  await open('invalid');
  await submit();
  await expect(dialog.locator('#run-create-summary')).toBeVisible();
  await prove(page, 'create-422');
  await expectNoSecretShapes(page, consoleLines);
});
