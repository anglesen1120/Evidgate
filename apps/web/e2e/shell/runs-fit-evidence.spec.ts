// The fit proof of the run detail's evidence panel and producer ledger, in real Chromium against the
// FIXTURES build: every state the screen can be asked for, axe in both themes, no sideways scroll
// with long, lengthened or doubled text, no status by colour alone, no pass claimed for unproven
// evidence and no secret-shaped text. `EVIDGATE_SHOTS=<abs dir>` also writes one shot per state.
import { expect, test, type Locator, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import { runDetailPath, type RunDetailAddress } from './run-detail.support';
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
import { LOCALES, seedStoredTheme, THEMES, withVariants, type ShellTheme } from './support';

const SCREEN = '05-evidence';
const PASS_WORD = /\bpass(?:ed|ing)?\b|\bđạt\b/iu;

interface State {
  readonly id: string;
  readonly address?: Omit<RunDetailAddress, 'tab' | 'revisions' | 'run'>;
  /** Fixture variants `runDetailPath` has no typed option for. */
  readonly run?: string;
  readonly revisions?: string;
  readonly latency?: number;
  /** Drives the page to the state and waits for the element that names it. */
  readonly reach: (page: Page) => Promise<unknown>;
}

const panel = (page: Page): Locator => page.locator('#evidence-panel');
const producers = (page: Page): Locator => page.locator('#producers');
const see = (locator: Locator) => expect(locator.first()).toBeVisible();
const selector = (page: Page): Locator => page.locator('[data-evidence-revision-select]');
const FAIL_MISSING = { decision: 'evaluated-fail-missing-shard' } as const;

const STATES: readonly State[] = [
  {
    id: 'missing',
    address: FAIL_MISSING,
    reach: (page) => see(page.locator('[data-evidence-missing]')),
  },
  { id: 'pending', reach: (page) => see(page.locator('[data-evidence-evaluation]')) },
  {
    id: 'historical',
    address: { ...FAIL_MISSING, evidenceRevision: 1 },
    reach: (page) => see(page.locator('[data-evidence-newer]')),
  },
  {
    id: 'all-reasons',
    revisions: 'all-reasons',
    reach: (page) => expect(page.locator('[data-evidence-missing] li')).toHaveCount(8),
  },
  {
    id: 'older-not-loaded',
    revisions: 'paged',
    address: { evidenceRevision: 1 },
    reach: (page) => see(page.locator('[data-evidence-search-older]')),
  },
  {
    id: 'older-loaded',
    revisions: 'paged',
    address: { evidenceRevision: 1 },
    reach: async (page) => {
      await page.locator('[data-evidence-load-older]').click();
      await expect(selector(page)).toContainText('Revision 1');
    },
  },
  {
    id: 'older-loading',
    revisions: 'paged',
    latency: 2000,
    reach: async (page) => {
      await page.locator('[data-evidence-load-older]').click();
      await expect(page.locator('[data-evidence-load-older]')).toBeDisabled();
      await expect(panel(page)).toHaveAttribute('aria-busy', 'true');
    },
  },
  {
    id: 'older-429',
    revisions: 'paged-refused',
    reach: async (page) => {
      await page.locator('[data-evidence-load-older]').click();
      await see(panel(page).locator('app-retry-after'));
      await see(selector(page));
    },
  },
  {
    id: 'pin-unavailable',
    address: { evidenceRevision: 9 },
    reach: (page) => see(page.locator('[data-evidence-selected-unavailable]')),
  },
  {
    id: 'empty',
    revisions: 'empty',
    reach: (page) => see(page.locator('[data-evidence-empty]')),
  },
  {
    id: 'collecting',
    run: 'collecting',
    revisions: 'empty',
    reach: (page) => see(page.locator('[data-evidence-empty]')),
  },
  {
    id: 'loading',
    revisions: 'slow',
    reach: (page) => see(panel(page).locator('app-loading-pattern')),
  },
  {
    id: 'error-503',
    revisions: 'unavailable',
    reach: (page) => expect(panel(page)).toContainText('018f0000-0000-7000-8000-00000000ee03'),
  },
  {
    id: 'forbidden-403',
    revisions: 'forbidden',
    reach: (page) => expect(panel(page)).toContainText('018f0000-0000-7000-8000-000000000e403'),
  },
  {
    id: 'not-found-404',
    revisions: 'not-found',
    reach: (page) => expect(panel(page)).toContainText('018f0000-0000-7000-8000-000000000e404'),
  },
  {
    id: 'rate-limited-429',
    revisions: 'rate-limited',
    reach: (page) => see(panel(page).getByRole('button')),
  },
  {
    id: 'slot-states',
    run: 'slot-states',
    reach: (page) => see(producers(page).locator('[data-count-mismatch]')),
  },
  {
    id: 'late-events',
    run: 'late-events',
    reach: (page) => see(producers(page).locator('[data-run-after-cancel]')),
  },
  {
    id: 'canceled',
    run: 'canceled',
    reach: (page) => see(producers(page).locator('[data-producer-slot]')),
  },
  {
    id: 'no-producers',
    run: 'no-producers',
    reach: (page) => see(producers(page).locator('[data-state="empty"]')),
  },
  {
    id: 'long-producers',
    run: 'long-producers',
    reach: (page) => see(producers(page).locator('[data-count-mismatch]')),
  },
  {
    id: 'many-producers-page-2',
    run: 'many-producers',
    reach: async (page) => {
      await producers(page)
        .locator('app-data-table-pager')
        .getByRole('button', { name: /next/iu })
        .click();
      await expect(producers(page).locator('[data-producer-slot="shard-21"]')).toBeVisible();
    },
  },
  {
    id: 'revision-list-open',
    reach: async (page) => {
      await selector(page).click();
      await see(page.getByRole('option'));
    },
  },
  {
    id: 'pin-help-open',
    reach: async (page) => {
      await panel(page).locator('app-field-hint button').click();
      await expect(page.locator('body')).toContainText('stays pinned');
    },
  },
];

interface Options {
  readonly locale?: (typeof LOCALES)[number];
  readonly theme?: ShellTheme;
  readonly width?: number;
}

async function open(page: Page, state: State, options: Options = {}): Promise<void> {
  const { locale = 'en', theme = 'light', width = 1440 } = options;
  await page.setViewportSize(fitViewport(width));
  await seedStoredTheme(page, theme);
  const extra = [
    ...(state.run === undefined ? [] : [`?fixture.variant.getRun=detail-${state.run}`]),
    ...(state.revisions === undefined
      ? []
      : [`?fixture.variant.listEvidenceRevisions=${state.revisions}`]),
    ...(state.latency === undefined ? [] : [`?fixture.latency=${state.latency}`]),
  ];
  // A variant given twice keeps the last value, so `extra` overrides the default `ready` run.
  const path = runDetailPath({ ...state.address, locale, tab: 'evidence' });
  await page.goto(withVariants(path, extra));
  // A delayed backend answers the session and run reads one after another before the panel mounts.
  await expect(panel(page)).toBeVisible({ timeout: 30_000 });
}

async function expectHonest(page: Page): Promise<void> {
  await expect(panel(page)).not.toContainText(PASS_WORD);
  await expect(producers(page)).not.toContainText(PASS_WORD);
  await expect(page.locator('#evidence-panel .status-pill--success')).toHaveCount(0);
  await expect(page.locator('#producers .status-pill--success')).toHaveCount(0);
}

async function expectNoSidewaysScroll(page: Page, context: string): Promise<void> {
  expect(await documentOverflow(page), `sideways scroll: ${context}`).toBeLessThanOrEqual(0);
}

const byId = (id: string): State => {
  const found = STATES.find((state) => state.id === id);
  if (!found) throw new Error(`no state ${id}`);
  return found;
};

test.describe('evidence panel fit: every state', () => {
  for (const state of STATES) {
    test(`${state.id} is reachable, clean and claims no pass`, async ({ page }) => {
      const lines = captureConsole(page);
      await open(page, state);
      await state.reach(page);
      await shot(page, shotName(SCREEN, state.id, 'en', 'light', 1440));
      await expectHonest(page);
      expect(await colourOnlyStatuses(page)).toEqual([]);
      await expectNoSecretShapes(page, lines);
      await expectNoA11yViolations(page, `${state.id} light`);
    });
  }
});

test.describe('evidence panel fit: dark theme', () => {
  // A click held open by latency is scanned once, in light: the busy state adds no new colour.
  for (const state of STATES.filter((candidate) => candidate.latency === undefined)) {
    test(`${state.id} is axe clean in dark`, async ({ page }) => {
      await open(page, state, { theme: 'dark' });
      await state.reach(page);
      await expectNoA11yViolations(page, `${state.id} dark`);
    });
  }
});

test.describe('evidence panel fit: filled state matrix', () => {
  for (const width of [1440, 390]) {
    for (const theme of THEMES) {
      for (const locale of LOCALES) {
        test(`missing at ${width} ${theme} ${locale}`, async ({ page }) => {
          await open(page, byId('missing'), { width, theme, locale });
          await see(page.locator('[data-evidence-missing]'));
          await shot(page, shotName(SCREEN, 'missing', locale, theme, width));
          await expectNoSidewaysScroll(page, `${width} ${theme} ${locale}`);
          await expectHonest(page);
          await expectNoA11yViolations(page, `missing ${width} ${theme} ${locale}`);
        });
      }
    }
  }
});

test.describe('evidence panel fit: widths and long text', () => {
  const LONGEST = ['missing', 'all-reasons', 'long-producers', 'slot-states', 'older-429', 'empty'];
  for (const id of LONGEST) {
    for (const locale of LOCALES) {
      test(`${id} never scrolls sideways in ${locale}`, async ({ page }) => {
        const state = byId(id);
        await open(page, state, { locale });
        // These states are reached through data attributes, so one path serves both locales.
        await state.reach(page);
        for (const width of FIT_WIDTHS) {
          await page.setViewportSize(fitViewport(width));
          await expectNoSidewaysScroll(page, `${id} ${locale} ${width}`);
        }
      });

      for (const [name, stretch] of [
        ['40% longer copy', inflateCopy],
        ['200% text', enlargeText],
      ] as const) {
        test(`${id} holds ${name} in ${locale}`, async ({ page }) => {
          const state = byId(id);
          await open(page, state, { locale });
          await state.reach(page);
          await stretch(page);
          for (const width of FIT_WIDTHS) {
            await page.setViewportSize(fitViewport(width));
            await expectNoSidewaysScroll(page, `${id} ${locale} ${width} ${name}`);
          }
          await shot(
            page,
            shotName(SCREEN, `${id}-${name.split('%')[0]}pct`, locale, 'light', 390),
          );
        });
      }
    }
  }
});

test.describe('evidence panel fit: structure', () => {
  test('keeps completeness, outcome and decision as separate labelled facts', async ({ page }) => {
    await open(page, byId('missing'));
    await byId('missing').reach(page);
    const labels = page.locator('app-run-detail-page dl dt');
    for (const label of ['Evidence completeness', 'Test outcome', 'Stored run decision']) {
      await expect(labels.filter({ hasText: label })).toHaveCount(1);
    }
  });

  test('jumps to a section without leaving the view', async ({ page }) => {
    await open(page, byId('missing'));
    await byId('missing').reach(page);
    const url = page.url();
    const links = page.locator('[data-evidence-sections] a');
    await expect(links).toHaveCount(2);
    await links.nth(1).click();
    await expect(producers(page)).toBeFocused();
    await links.nth(0).focus();
    await page.keyboard.press('Enter');
    await expect(page.locator('#evidence-missing-title')).toBeFocused();
    expect(page.url()).toBe(url);
  });

  test('offers no jump to a section a complete revision does not render', async ({ page }) => {
    await open(page, byId('pending'));
    await byId('pending').reach(page);
    await expect(page.locator('[data-evidence-sections] a')).toHaveCount(1);
  });

  test('keeps each reason code and its copy action on one line', async ({ page }) => {
    await open(page, byId('all-reasons'), { width: 390 });
    await byId('all-reasons').reach(page);
    const rows = await page.locator('[data-evidence-missing] li').evaluateAll((items) =>
      items.map((item) => {
        const code = item.querySelector('code')?.getBoundingClientRect();
        const copy = item.querySelector('button')?.getBoundingClientRect();
        return code && copy ? copy.top < code.bottom && copy.left >= code.left : false;
      }),
    );
    expect(rows).toEqual(Array.from({ length: 8 }, () => true));
  });
});
