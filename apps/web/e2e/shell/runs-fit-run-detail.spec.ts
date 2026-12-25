// The fit proof of the run detail screen (header, Attempts, Live decision, Context, cancel) in
// real Chromium against the FIXTURES build; the evidence tab's own content has its proof beside it.
// It drives every state the screen has, then proves axe (colour-contrast enabled) clean in light and
// dark, no sideways document scroll at 1440/900/768/390 with long strings, longer copy and 200 %
// text, no status by colour alone, and no token in the DOM, storage or console. With
// `EVIDGATE_SHOTS` set, each state is written as a screenshot.
import { expect, test, type Page } from '@playwright/test';

import runDetail from '../../../../fixtures/web-api/run-detail/input.json';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { expectStage, moveRun, openSampleStep } from './onboarding-sample-run-support';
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

const SCREEN = 'run-detail';
const READ_ONLY = 'settings-policy-readonly';
const CAN_CANCEL = 'run-actions';

interface Address {
  readonly run?: string;
  readonly grant?: string;
  readonly locale?: ShellLocale;
  readonly query?: readonly string[];
}

/** One run's review address; `query` entries are `key=value` pairs such as a fixture variant. */
function address({ run = 'detail-ready', grant = READ_ONLY, locale = 'en', query = [] }: Address) {
  return withVariants(
    localePath(
      locale,
      `/dev/run-detail/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/runs/${runDetail.body.run_id}`,
    ),
    [`?fixture.variant.listPermissions=${grant}`, `?fixture.variant.getRun=${run}`].concat(
      query.map((pair) => `?${pair}`),
    ),
  );
}

const variant = (operation: string, name: string) => `fixture.variant.${operation}=${name}`;

async function open(page: Page, options: Address = {}): Promise<void> {
  await page.goto(address(options));
  // A latency toggle also delays the session reads in front of the run.
  await expect(page.locator('app-run-header')).toBeVisible({ timeout: 20_000 });
  await page.evaluate(() => document.fonts.ready);
}

/** The attempts tab is ready once its rows, or its own empty or error state, are on screen. */
async function openAttempts(page: Page, options: Address = {}): Promise<void> {
  await open(page, options);
  await expect(page.locator('app-attempts-table [data-attempt-row]').first()).toBeVisible();
}

const stateName = (state: string) => shotName(SCREEN, state, 'en', 'light', 1440);

interface State {
  readonly id: string;
  readonly at: Address;
  /** What proves the state is on screen. */
  readonly ready: (page: Page) => Promise<void>;
}

const see = (selector: string, text?: string | RegExp) => async (page: Page) => {
  const target = page.locator(selector).first();
  await expect(target).toBeVisible();
  if (text !== undefined) await expect(target).toContainText(text);
};

const DECISION = 'app-decision-view';
const decisionAt = (name: string): Address => ({
  query: ['tab=decision', variant('getRunDecision', name)],
});

const STATES: readonly State[] = [
  { id: 'filled', at: {}, ready: see('app-attempts-table [data-attempt-row]') },
  {
    id: 'attempts-empty',
    at: { query: [variant('listRunAttempts', 'empty')] },
    ready: see('app-attempts-table', 'No attempts recorded'),
  },
  {
    id: 'attempts-unavailable',
    at: { query: [variant('listRunAttempts', 'unavailable')] },
    ready: see('app-attempts-table', '018f0000-0000-7000-8000-00000000ea14'),
  },
  {
    id: 'collecting',
    at: { run: 'detail-collecting', grant: CAN_CANCEL },
    ready: see('app-run-header', 'Collecting'),
  },
  {
    id: 'no-cancel-permission',
    at: { run: 'detail-collecting' },
    ready: see('#run-cancel-disabled-reason', 'run:cancel'),
  },
  {
    id: 'incomplete',
    at: { run: 'detail-incomplete', query: [variant('listEvidenceRevisions', 'all-reasons')] },
    ready: see('[data-run-missing-summary]', 'Collection is incomplete'),
  },
  {
    id: 'no-evidence',
    at: {
      run: 'detail-null-evidence',
      query: [variant('listEvidenceRevisions', 'empty')],
    },
    ready: see('[data-evidence-completeness]', 'Unavailable'),
  },
  { id: 'canceled', at: { run: 'detail-canceled' }, ready: see('app-run-header', 'Canceled') },
  {
    id: 'late-evidence',
    at: { run: 'detail-late-events', query: ['tab=context'] },
    ready: see('[data-after-cancel-count]', '3'),
  },
  {
    id: 'long-strings',
    at: { run: 'detail-long-strings', grant: CAN_CANCEL },
    ready: see('[data-run-ref]', 'checkout-order-confirmation'),
  },
  {
    id: 'decision-pending',
    at: decisionAt('ok'),
    ready: see(`${DECISION} [data-decision-pending]`),
  },
  {
    id: 'decision-fail',
    at: decisionAt('evaluated-fail-missing-shard'),
    ready: see(`${DECISION} [data-decision-summary]`, 'FAIL'),
  },
  {
    id: 'decision-pass',
    at: decisionAt('evaluated-pass'),
    ready: see(`${DECISION} [data-decision-summary]`, 'PASS'),
  },
  { id: 'decision-shadow', at: decisionAt('shadow-refused'), ready: see(DECISION) },
  { id: 'decision-unavailable', at: decisionAt('unavailable'), ready: see(DECISION, 'Retry') },
  {
    id: 'context-release',
    at: { run: 'detail-release', query: ['tab=context'] },
    ready: see('[data-release-panel]', 'Release components'),
  },
  {
    id: 'context-releases',
    at: { run: 'detail-releases', query: ['tab=context'] },
    ready: see('#release-choice'),
  },
  {
    id: 'context-no-release',
    at: { query: ['tab=context'] },
    ready: see('[data-release-unbound]'),
  },
  {
    id: 'context-release-refused',
    at: { run: 'detail-release-refused', query: ['tab=context'] },
    ready: see('[data-release-panel]'),
  },
  {
    id: 'context-history',
    at: { run: 'detail-with-history', query: ['tab=context'] },
    ready: see('[data-run-timeline]', 'Queued'),
  },
  {
    id: 'error-503',
    at: { run: 'detail-unavailable' },
    ready: see('app-run-detail-page app-request-state', '018f0000-0000-7000-8000-00000000f503'),
  },
  {
    id: 'error-429',
    at: { run: 'detail-rate-limited' },
    ready: see('app-run-detail-page app-request-state', '018f0000-0000-7000-8000-00000000f429'),
  },
  {
    id: 'error-403',
    at: { run: 'detail-forbidden' },
    ready: see('app-run-detail-page app-request-state', 'Not authorized'),
  },
  {
    id: 'error-404',
    at: { run: 'detail-not-found' },
    ready: see('app-run-detail-page app-request-state', 'Not found'),
  },
];

test.describe('every state, desktop, light, en', () => {
  for (const state of STATES) {
    test(state.id, async ({ page }) => {
      const lines = captureConsole(page);
      await page.setViewportSize(fitViewport(1440));
      await page.goto(address(state.at));
      await state.ready(page);
      await page.evaluate(() => document.fonts.ready);
      expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
      expect(await colourOnlyStatuses(page)).toEqual([]);
      await expectNoSecretShapes(page, lines);
      await shot(page, stateName(state.id));
    });
  }

  test('the after-cancel note stays inside the timeline card', async ({ page }) => {
    await open(page, { run: 'detail-late-events', query: ['tab=context'] });
    const note = page.locator('[data-after-cancel-note]');
    for (const width of [1440, 390]) {
      await page.setViewportSize(fitViewport(width));
      const spill = await note.evaluate(
        (element) =>
          element.getBoundingClientRect().right -
          (element.parentElement?.getBoundingClientRect().right ?? 0),
      );
      expect(spill, `${width}`).toBeLessThan(0);
    }
  });

  test('loading', async ({ page }) => {
    await page.goto(address({ query: ['fixture.latency=2500'] }));
    await expect(page.locator('app-run-detail-page app-loading-pattern').first()).toBeVisible({
      timeout: 20_000,
    });
    await shot(page, stateName('loading'));
  });

  test('signed out while reading the run', async ({ page }) => {
    await page.goto(address({ run: 'detail-unauthenticated' }));
    await expect(page.getByRole('heading', { name: 'Sign in to Evidgate' })).toBeVisible();
    await expect(page.locator('app-run-header')).toHaveCount(0);
    await shot(page, stateName('error-401'));
  });

  test('attempt inspector dialog', async ({ page }) => {
    const lines = captureConsole(page);
    await openAttempts(page);
    await page.locator('app-attempts-table button[aria-haspopup="dialog"]').first().click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await expectNoA11yViolations(page, 'attempt inspector');
    await expectNoSecretShapes(page, lines);
    await shot(page, stateName('attempt-inspector'));
  });
});

test.describe('cancel command', () => {
  let lines: string[] = [];
  test.beforeEach(({ page }) => {
    lines = captureConsole(page);
  });
  test.afterEach(async ({ page }) => {
    await expectNoSecretShapes(page, lines);
  });
  async function openDialog(page: Page, run: string, query: readonly string[] = []) {
    await open(page, { run, grant: CAN_CANCEL, query });
    await page.locator('[data-run-cancel-trigger]').click();
    const dialog = page.getByRole('alertdialog');
    await expect(dialog).toBeVisible();
    return dialog;
  }

  test('dialog and its invalid reason', async ({ page }) => {
    const dialog = await openDialog(page, 'detail-collecting');
    await shot(page, stateName('cancel-dialog'));
    await dialog.getByRole('textbox').fill('   ');
    await dialog.locator('[data-run-cancel-confirm]').click();
    await expect(dialog.getByRole('textbox')).toHaveAttribute('aria-invalid', 'true');
    await expectNoA11yViolations(page, 'cancel dialog, invalid reason');
    await shot(page, stateName('cancel-dialog-invalid'));
  });

  test('submitting keeps the confirm button natively disabled', async ({ page }) => {
    const dialog = await openDialog(page, 'detail-collecting', ['fixture.latency=1500']);
    await dialog.locator('[data-run-cancel-confirm]').click();
    await expect(dialog.locator('[data-run-cancel-confirm]')).toBeDisabled();
    await shot(page, stateName('cancel-submitting'));
  });

  // A 403 reads as the shared "Not authorized" state; the other refusals carry their request id.
  for (const [name, shown] of [
    ['forbidden', 'Not authorized'],
    ['conflict', '018f0000-0000-7000-8000-00000000f409'],
    ['rate-limited', '018f0000-0000-7000-8000-00000000f429'],
  ] as const) {
    test(`refused: ${name}`, async ({ page }) => {
      const dialog = await openDialog(page, 'detail-collecting', [variant('cancelRun', name)]);
      await dialog.locator('[data-run-cancel-confirm]').click();
      await expect(dialog).toContainText(shown);
      await expect(dialog.locator('[data-run-cancel-confirm]')).toBeDisabled();
      await expectNoA11yViolations(page, `cancel refused, ${name}`);
      await shot(page, stateName(`cancel-${name}`));
      // The disabled confirm must not strand focus outside the dialog, where Escape is not heard.
      await page.keyboard.press('Escape');
      await expect(dialog).toBeHidden();
    });
  }

  test('recorded, polling, then canceled', async ({ page }) => {
    const dialog = await openDialog(page, 'detail-cancel-poll');
    await dialog.locator('[data-run-cancel-confirm]').click();
    const status = page.locator('[data-run-cancel-status]');
    await expect(status).toContainText('202 · Cancel request recorded');
    await shot(page, stateName('cancel-polling'));
    await expect(page.locator('app-run-header')).toContainText('Canceled', { timeout: 15_000 });
    await shot(page, stateName('cancel-canceled'));
  });
});

test.describe('the filled screen in every locale, theme and width', () => {
  for (const locale of LOCALES) {
    for (const theme of THEMES) {
      for (const width of [1440, 390]) {
        test(`${locale} ${theme} ${width}`, async ({ page }) => {
          await seedStoredTheme(page, theme);
          await page.setViewportSize(fitViewport(width));
          await openAttempts(page, { run: 'detail-collecting', grant: CAN_CANCEL, locale });
          expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
          await shot(page, shotName(SCREEN, 'filled', locale, theme, width));
        });
      }
    }
  }
});

test.describe('axe, colour contrast on', () => {
  for (const theme of THEMES) {
    for (const state of STATES) {
      test(`${state.id} ${theme}`, async ({ page }) => {
        await seedStoredTheme(page, theme);
        await page.goto(address(state.at));
        await state.ready(page);
        await page.evaluate(() => document.fonts.ready);
        await expectNoA11yViolations(page, `${state.id} (${theme})`);
      });
    }
  }
});

const STRETCHED: readonly { readonly id: string; readonly at: Address; readonly ready: string }[] =
  [
    {
      id: 'attempts',
      at: { run: 'detail-long-strings', grant: CAN_CANCEL },
      ready: '[data-attempt-row]',
    },
    {
      id: 'decision',
      at: decisionAt('evaluated-fail-missing-shard'),
      ready: '[data-decision-summary]',
    },
    {
      id: 'context',
      at: { run: 'detail-releases', query: ['tab=context'] },
      ready: '#release-choice',
    },
    {
      id: 'history',
      at: { run: 'detail-with-history', query: ['tab=context'] },
      ready: '[data-run-timeline]',
    },
  ];

test('sample run attempts table with attempt ids fits 390 and 1440', async ({ page }) => {
  for (const locale of LOCALES) {
    await openSampleStep(page, locale);
    await moveRun(page, 'complete', 'pass');
    await expectStage(page, 'complete');
    await expect(page.locator('app-attempts-table [data-attempt-id]').first()).toBeVisible();
    for (const width of [390, 1440]) {
      await page.setViewportSize(fitViewport(width));
      // The table swaps to records from a resize observer, a frame after the viewport changes.
      await expect.poll(() => documentOverflow(page), `${locale} ${width}`).toBeLessThanOrEqual(0);
      const past = await page.locator('app-attempts-table').evaluate((table) => {
        const limit = table.getBoundingClientRect().right;
        return [...table.querySelectorAll('[data-attempt-id]')].filter(
          (line) => line.getBoundingClientRect().right > limit + 1,
        ).length;
      });
      expect(past, `${locale} ${width} id lines past the table`).toBe(0);
      await shot(page, shotName(SCREEN, 'sample-run-attempt-id', locale, 'light', width));
    }
  }
});

test.describe('no sideways scroll', () => {
  for (const locale of LOCALES) {
    for (const surface of STRETCHED) {
      test(`${surface.id} ${locale}: four widths, longer copy and 200 % text`, async ({ page }) => {
        await page.goto(address({ ...surface.at, locale }));
        await expect(page.locator(surface.ready).first()).toBeVisible();
        for (const width of FIT_WIDTHS) {
          await page.setViewportSize(fitViewport(width));
          expect(await documentOverflow(page), `${width}`).toBeLessThanOrEqual(0);
        }
        await inflateCopy(page);
        for (const width of FIT_WIDTHS) {
          await page.setViewportSize(fitViewport(width));
          expect(await documentOverflow(page), `longer copy ${width}`).toBeLessThanOrEqual(0);
        }
        await shot(page, shotName(SCREEN, `${surface.id}-longer`, locale, 'light', 390));
        await enlargeText(page);
        for (const width of FIT_WIDTHS) {
          await page.setViewportSize(fitViewport(width));
          expect(await documentOverflow(page), `200 % ${width}`).toBeLessThanOrEqual(0);
        }
        await shot(page, shotName(SCREEN, `${surface.id}-200`, locale, 'light', 390));
      });
    }
  }
});
