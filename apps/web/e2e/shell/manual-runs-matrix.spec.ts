// Every state of the manual-run screens, driven once at desktop in light/en with axe and heading
// order; the main state of each screen at 1440/768/390 x light/dark x en/vi without sideways
// scroll; recording, attaching and closing at 390; and the requirement Links case table in two
// engines. One screenshot per state or combination goes outside the repo (see `shotsDir`).
import { existsSync, mkdirSync } from 'node:fs';
import { expect, test, webkit, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  expectAnnounced,
  expectHeadingOrder,
  grant,
  installDownloads,
  installUploads,
  manualPath,
  newRunPath,
  openRun,
  pngFile,
  RELEASE,
  RUN,
  runPath,
  shotsDir,
  STATUS,
  variant,
  WORDS,
} from './manual-runs.support';
import { expectNoHorizontalScroll } from './report.support';
import {
  fixturesBaseUrl,
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  withVariants,
  type ShellLocale,
  type ShellTheme,
} from './support';

const WRITE = [grant('write')];
/** States rendered by a shared pattern panel; the pattern's own h2 is the top heading. */
const PATTERN_ONLY = new Set([
  'list-forbidden',
  'create-forbidden',
  'run-forbidden',
  'run-not-found',
]);

/** The pattern panels carry no page h1; their levels must still never skip one. */
async function expectPatternHeadingOrder(page: Page, context: string): Promise<void> {
  const levels = await page
    .locator('#main-content')
    .evaluate((main) =>
      [...main.querySelectorAll('h1, h2, h3, h4, h5, h6')]
        .filter((heading) => heading.getBoundingClientRect().width > 0)
        .map((heading) => Number(heading.tagName.slice(1))),
    );
  expect(levels.length, `${context} has headings`).toBeGreaterThan(0);
  for (let index = 1; index < levels.length; index += 1) {
    expect(levels[index] ?? 9, `${context}: ${levels.join(',')}`).toBeLessThanOrEqual(
      (levels[index - 1] ?? 0) + 1,
    );
  }
}
const REQUIREMENT_WITH_CASES = 'a7130000-0000-4000-8000-000000000002';
const UNKNOWN_NODE = '018f0000-0000-7000-8000-0000000000ee';
const PROJECT_PATH = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;

test.beforeAll(() => {
  mkdirSync(shotsDir(), { recursive: true });
});

async function shot(page: Page, name: string): Promise<void> {
  await page.screenshot({ path: `${shotsDir()}/${name}.png`, fullPage: true });
}

async function fillCreate(page: Page, mode: number): Promise<void> {
  await page.locator('#manual-run-name').fill('Checkout pass');
  await page.locator('#manual-run-build').fill('storefront 2026.12.4');
  const modeLabel = ['Feature node', 'Requirements', 'Chosen cases'][mode] ?? 'Chosen cases';
  await page.locator('#manual-run-mode').click();
  await page.getByRole('option', { name: modeLabel, exact: true }).click();
  await expect(page.locator('#manual-run-mode')).toContainText(modeLabel);
  const boxes = mode === 2 ? 'app-manual-run-case-picker' : 'app-report-picker-list';
  await expect(page.locator(`${boxes} [role="checkbox"]`).first()).toBeVisible();
  for (let index = 0; index < 2; index += 1) {
    await page.locator(`${boxes} [role="checkbox"]`).nth(index).focus();
    await page.keyboard.press('Space');
  }
}

async function checkReference(page: Page, field: string, id: string): Promise<void> {
  await page.locator(field).fill(id);
  await page.locator(field).blur();
  await expect(page.locator('[data-check-result]').first()).toBeVisible();
}

function releasePath(id: string): string {
  return `${PROJECT_PATH}/authoring/reports/new?manual_run_id=${id}`;
}

async function pressResult(page: Page, status: string): Promise<void> {
  await page.locator(`[data-result-buttons] [data-result="${status}"]`).click();
}

async function openClose(page: Page): Promise<void> {
  await page.locator('[data-close-run]').click();
  await expect(page.locator('[data-close-dialog]')).toBeVisible();
}

async function startFreshRun(page: Page): Promise<void> {
  await page.goto(newRunPath('en', [...WRITE, variant('listManualCases', 'bulk')]));
  await fillCreate(page, 2);
  await page.locator('[data-start]').click();
  await expect(page.locator('[data-created]')).toBeVisible();
  await expect(page.locator('[data-case-heading]')).toBeVisible();
}

async function attach(page: Page, name: string, phase: string): Promise<void> {
  await page.locator('[data-file-input]').setInputFiles(pngFile(name));
  await expect(page.locator('[data-file]').last()).toHaveAttribute('data-phase', phase);
}

interface State {
  readonly id: string;
  readonly open: (page: Page) => Promise<void>;
}

const go = (path: string) => async (page: Page) => {
  await page.goto(path);
};
const listState = (id: string, queries: readonly string[], ready: string): State => ({
  id,
  open: async (page) => {
    await page.goto(manualPath('en', '', queries));
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
const runState = (
  id: string,
  run: string,
  queries: readonly string[],
  ready: string,
  position?: number,
): State => ({
  id,
  open: async (page) => {
    await page.goto(runPath('en', run, queries, position));
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
const recordState = (id: string, queries: readonly string[], ready: string): State => ({
  id,
  open: async (page) => {
    await page.goto(runPath('en', RUN.open, [...WRITE, ...queries], 5));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await pressResult(page, 'passed');
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
const createState = (
  id: string,
  queries: readonly string[],
  ready: string,
  drive?: (page: Page) => Promise<void>,
): State => ({
  id,
  open: async (page) => {
    await page.goto(newRunPath('en', queries));
    await expect(page.locator('#manual-run-name, app-forbidden-pattern').first()).toBeVisible();
    if (drive !== undefined) await drive(page);
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
const fileState = (
  id: string,
  name: string,
  phase: string,
  queries: readonly string[] = [],
): State => ({
  id,
  open: async (page) => {
    await installUploads(page, { delayMs: 60_000 });
    await page.goto(runPath('en', RUN.open, [...WRITE, ...queries], 5));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await attach(page, name, phase);
  },
});
const closeState = (id: string, run: string, queries: readonly string[], ready: string): State => ({
  id,
  open: async (page) => {
    await page.goto(runPath('en', run, [...WRITE, ...queries]));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await page.locator('[data-close-run]').click();
    await expect(page.locator('[data-close-dialog]')).toBeVisible();
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
const summaryState = (
  id: string,
  run: string,
  queries: readonly string[],
  ready: string,
): State => ({
  id,
  open: async (page) => {
    await page.goto(manualPath('en', `/${run}?view=summary`, [...WRITE, ...queries]));
    await expect(page.locator(ready).first()).toBeVisible();
  },
});

const STATES: readonly State[] = [
  listState('list-filled', WRITE, 'app-data-table'),
  listState('list-empty', [...WRITE, variant('listManualRuns', 'empty')], 'app-empty-pattern'),
  listState('list-loading', [...WRITE, variant('listManualRuns', 'loading')], '[aria-busy="true"]'),
  listState(
    'list-error',
    [...WRITE, variant('listManualRuns', 'unavailable')],
    'app-error-pattern',
  ),
  listState(
    'list-rate-limited',
    [...WRITE, variant('listManualRuns', 'rate-limited')],
    'app-retry-after',
  ),
  {
    id: 'list-page-error',
    open: async (page) => {
      await page.goto(
        manualPath('en', '', [...WRITE, variant('listManualRuns', 'page-two-error')]),
      );
      await expect(page.locator('app-data-table')).toBeVisible();
      await page.getByRole('button', { name: 'Next page' }).click();
      await expect(page.locator('[data-page-error]')).toBeVisible();
    },
  },
  listState('list-read-only', [grant('read')], `text=${WORDS.en.readOnly}`),
  listState('list-forbidden', [grant('none')], 'app-forbidden-pattern'),
  createState('create-form', WRITE, '#manual-run-name'),
  createState('create-forbidden', [grant('read')], 'app-forbidden-pattern'),
  createState('create-client-invalid', WRITE, '#manual-run-errors', (page) =>
    page.locator('[data-start]').click(),
  ),
  createState(
    'create-busy',
    [...WRITE, variant('listManualCases', 'bulk'), variant('createManualRun', 'slow')],
    '[data-start][aria-disabled="true"]',
    async (page) => {
      await fillCreate(page, 2);
      await page.locator('[data-start]').click();
    },
  ),
  createState(
    'create-invalid-selection',
    [...WRITE, variant('listManualCases', 'bulk'), variant('createManualRun', 'invalid')],
    'text=No approved case in this selection',
    async (page) => {
      await fillCreate(page, 2);
      await page.locator('[data-start]').click();
    },
  ),
  createState(
    'create-unknown-outcome',
    [...WRITE, variant('listManualCases', 'bulk'), variant('createManualRun', 'unknown')],
    '[data-unknown]',
    async (page) => {
      await fillCreate(page, 2);
      await page.locator('[data-start]').click();
    },
  ),
  createState(
    'create-mode-requirements',
    WRITE,
    'app-manual-run-selection [data-selected-count]',
    (page) => fillCreate(page, 1),
  ),
  createState(
    'create-mode-cases',
    [...WRITE, variant('listManualCases', 'bulk')],
    'app-manual-run-case-picker [data-selected-count]',
    (page) => fillCreate(page, 2),
  ),
  {
    id: 'create-prefill-requirement',
    open: async (page) => {
      await page.goto(`${newRunPath('en', WRITE)}&requirement_id=${REQUIREMENT_WITH_CASES}`);
      await expect(page.locator('[data-prefill-path]')).toBeVisible();
    },
  },
  {
    id: 'create-prefill-missing',
    open: async (page) => {
      await page.goto(`${newRunPath('en', WRITE)}&node_id=${UNKNOWN_NODE}`);
      await expect(page.locator('[data-prefill-error]')).toBeVisible();
    },
  },
  createState('create-release-active', WRITE, '[data-check-result]', (page) =>
    checkReference(page, '#manual-run-release', RELEASE.active),
  ),
  createState('create-release-draft', WRITE, '[data-check-result]', (page) =>
    checkReference(page, '#manual-run-release', RELEASE.draft),
  ),
  createState('create-release-not-found', WRITE, '[data-check-result]', (page) =>
    checkReference(page, '#manual-run-release', RELEASE.unknown),
  ),
  createState('create-release-unreadable', WRITE, '[data-check-result]', (page) =>
    checkReference(page, '#manual-run-release', RELEASE.unreadable),
  ),
  runState('run-open', RUN.open, WRITE, '[data-case-heading]', 1),
  runState('run-open-no-result', RUN.open, WRITE, '[data-case-heading]', 5),
  runState('run-read-only', RUN.open, [grant('read')], '[data-read-only]', 1),
  runState('run-forbidden', RUN.open, [grant('none')], 'app-forbidden-pattern'),
  runState(
    'run-not-found',
    RUN.open,
    [...WRITE, variant('getManualRun', 'not-found')],
    'app-not-found-pattern',
  ),
  runState(
    'run-error',
    RUN.open,
    [...WRITE, variant('getManualRun', 'unavailable')],
    'app-error-pattern',
  ),
  runState(
    'run-loading',
    RUN.open,
    [...WRITE, variant('getManualRun', 'loading')],
    '[aria-busy="true"]',
  ),
  runState(
    'run-pages-failed',
    RUN.big,
    [...WRITE, variant('getManualRun', 'pages-error')],
    '[data-pages-failed]',
  ),
  runState('run-bound', RUN.bound, WRITE, '[data-run-facts]'),
  runState('run-markup', RUN.markup, WRITE, '[data-case-heading]'),
  runState('run-linked-files', RUN.linked, WRITE, '[data-linked-file]'),
  runState('run-closed', RUN.closed, WRITE, '[data-receipt-heading]'),
  runState('run-closed-read-only', RUN.closed, [grant('read')], '[data-receipt-heading]'),
  recordState('run-saved', [], 'app-manual-run-latest-result app-status-pill'),
  recordState('run-saving', [variant('recordManualResult', 'slow')], '[data-saving]'),
  recordState(
    'run-unknown-outcome',
    [variant('recordManualResult', 'lost-once')],
    '[data-retry-result]',
  ),
  recordState(
    'run-refused',
    [variant('recordManualResult', 'refused')],
    '[data-intent-state="refused"]',
  ),
  recordState(
    'run-closed-by-other',
    [variant('recordManualResult', 'closed-by-other')],
    '[data-closed-by-other]',
  ),
  recordState('run-right-lost', [variant('recordManualResult', 'forbidden')], '[data-lost]'),
  {
    id: 'run-file-unavailable',
    open: async (page) => {
      await installUploads(page);
      await page.goto(
        runPath(
          'en',
          RUN.open,
          [...WRITE, variant('recordManualResult', 'artifact-unavailable')],
          5,
        ),
      );
      await expect(page.locator('[data-case-heading]')).toBeVisible();
      await attach(page, 'screen.png', 'ready');
      await pressResult(page, 'passed');
      await expect(page.locator('[data-file-problem]').first()).toBeVisible();
    },
  },
  {
    id: 'run-bind-dialog',
    open: async (page) => {
      await page.goto(runPath('en', RUN.open, WRITE));
      await page.locator('[data-change-release]').click();
      await expect(page.locator('[data-bind-dialog]')).toBeVisible();
    },
  },
  fileState('file-uploading', 'slow.png', 'uploading'),
  fileState('file-ready', 'ready.png', 'ready'),
  fileState('file-scan-pending', 'scan-pending.png', 'ready', [
    variant('completeManualEvidenceUpload', 'scan-pending'),
  ]),
  fileState('file-rejected', 'rejected.png', 'refused', [
    variant('completeManualEvidenceUpload', 'rejected'),
  ]),
  fileState('file-refused-too-large', 'too-large.png', 'refused'),
  fileState('file-failed', 'upload-failed.png', 'failed'),
  closeState('close-dialog', RUN.open, [], '[data-close-counts], [data-close-release]'),
  closeState(
    'close-counts-failed',
    RUN.open,
    [variant('getManualRunSummary', 'error')],
    '[data-close-counts-failed]',
  ),
  closeState('close-bound', RUN.bound, [], '[data-close-release]'),
  summaryState('summary-open', RUN.open, [], '[data-summary-nodes]'),
  summaryState('summary-closed', RUN.closed, [], '[data-summary-requirements]'),
  summaryState(
    'summary-loading',
    RUN.open,
    [variant('getManualRunSummary', 'loading')],
    '[aria-busy="true"]',
  ),
  summaryState(
    'summary-error',
    RUN.open,
    [variant('getManualRunSummary', 'error')],
    '[data-summary-failed]',
  ),
  summaryState(
    'summary-no-requirement',
    RUN.open,
    [variant('getManualRunSummary', 'no-requirements')],
    '[data-no-requirement]',
  ),
  {
    id: 'report-builder-manual-run',
    open: go(withVariants(localePath('en', releasePath(RUN.closed)), WRITE)),
  },
];

test.describe('manual-run states at desktop, light, en', () => {
  for (const state of STATES) {
    test(`state ${state.id}`, async ({ page }) => {
      await installDownloads(page);
      await seedStoredTheme(page, 'light');
      await page.setViewportSize({ width: 1440, height: 900 });
      await state.open(page);
      await shot(page, `state-${state.id}`);
      if (PATTERN_ONLY.has(state.id)) await expectPatternHeadingOrder(page, state.id);
      else await expectHeadingOrder(page, state.id);
      await expectNoA11yViolations(page, state.id);
    });
  }

  test('an eleventh file is refused before any upload', async ({ page }) => {
    const { puts } = await installUploads(page);
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.open, WRITE, 5));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    const files = Array.from({ length: 11 }, (_, index) => pngFile(`many-${index}.png`));
    await page.locator('[data-file-input]').setInputFiles(files);
    await expect(page.locator('[data-file-limit]')).toContainText(WORDS.en.filesLimit);
    await expect(page.locator('[data-file]')).toHaveCount(10);
    await expect.poll(() => puts.length).toBe(10);
    await shot(page, 'state-file-limit');
    await expectHeadingOrder(page, 'file-limit');
    await expectNoA11yViolations(page, 'file-limit');
  });

  test('state close-no-results', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await startFreshRun(page);
    await openClose(page);
    await expect(page.locator('[data-close-no-results]')).toBeVisible();
    await shot(page, 'state-close-no-results');
    await expectNoA11yViolations(page, 'close-no-results');
  });

  test('state close-busy, then receipt', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.open, [...WRITE, variant('closeManualRun', 'slow')]));
    await openClose(page);
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-close-confirm]')).toHaveAttribute('aria-disabled', 'true');
    await shot(page, 'state-close-busy');
    await expectNoA11yViolations(page, 'close-busy');
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    await expectAnnounced(page, WORDS.en.closeDone);
  });

  test('state close-refused (draft release)', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.draftBound, WRITE));
    await openClose(page);
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-close-refused]')).toBeVisible();
    await shot(page, 'state-close-refused');
    await expectNoA11yViolations(page, 'close-refused');
  });

  test('state close-unknown, then retry', async ({ page }) => {
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(runPath('en', RUN.open, [...WRITE, variant('closeManualRun', 'lost-once')]));
    await openClose(page);
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-close-unknown]')).toBeVisible();
    await shot(page, 'state-close-unknown');
    await expectNoA11yViolations(page, 'close-unknown');
    await page.locator('[data-close-retry]').click();
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
  });
});

interface Main {
  readonly id: string;
  readonly open: (page: Page, locale: ShellLocale) => Promise<void>;
}

const MAIN: readonly Main[] = [
  {
    id: 'list',
    open: async (page, locale) => {
      await page.goto(manualPath(locale, '', WRITE));
      await expect(page.locator('app-data-table')).toBeVisible();
    },
  },
  {
    id: 'create',
    open: async (page, locale) => {
      await page.goto(newRunPath(locale, WRITE));
      await expect(page.locator('#manual-run-name')).toBeVisible();
    },
  },
  {
    id: 'open-run',
    open: async (page, locale) => {
      await page.goto(runPath(locale, RUN.open, WRITE));
      await expect(page.locator('[data-rail]').first()).toBeVisible();
    },
  },
  {
    id: 'open-run-case',
    open: async (page, locale) => {
      await openRun(page, locale, RUN.open, WRITE, 2);
      await expect(page.locator('[data-result-buttons]')).toBeVisible();
    },
  },
  {
    id: 'closed-run',
    open: async (page, locale) => {
      await page.goto(runPath(locale, RUN.closed, WRITE));
      await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    },
  },
  {
    id: 'summary',
    open: async (page, locale) => {
      await page.goto(manualPath(locale, `/${RUN.open}?view=summary`, WRITE));
      await expect(page.locator('[data-summary-requirements]')).toBeVisible();
    },
  },
  {
    id: 'close-dialog',
    open: async (page, locale) => {
      await page.goto(runPath(locale, RUN.open, WRITE));
      await expect(page.locator('[data-close-run]')).toBeVisible();
      await openClose(page);
    },
  },
  {
    id: 'report-builder',
    open: async (page, locale) => {
      await page.goto(withVariants(localePath(locale, releasePath(RUN.closed)), WRITE));
      await expect(page.locator('#main-content h1')).toBeVisible();
    },
  },
];

const WIDTHS = [
  { width: 1440, height: 900 },
  { width: 768, height: 1024 },
  { width: 390, height: 844 },
] as const;

test.describe('main states across widths, themes and languages', () => {
  for (const locale of LOCALES) {
    for (const theme of THEMES) {
      for (const size of WIDTHS) {
        for (const main of MAIN) {
          const label = `${main.id} ${size.width} ${theme} ${locale}`;
          test(`matrix ${label}`, async ({ page }) => {
            await installDownloads(page);
            await seedStoredTheme(page, theme satisfies ShellTheme);
            await page.setViewportSize(size);
            await main.open(page, locale);
            await expect(page.locator('html')).toHaveAttribute('lang', locale);
            await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
            await expectNoHorizontalScroll(page, label);
            await shot(page, `matrix-${main.id}-${size.width}-${theme}-${locale}`);
          });
        }
      }
    }
  }
});

test.describe('390 px: recording, attaching and closing', () => {
  test('record a result, attach a file and close the run', async ({ page }) => {
    const words = WORDS.en;
    await installUploads(page);
    await installDownloads(page);
    await seedStoredTheme(page, 'light');
    await page.setViewportSize({ width: 390, height: 844 });
    await openRun(page, 'en', RUN.open, WRITE, 5);
    await expectNoHorizontalScroll(page, 'case view');
    await shot(page, 'phone-case-view');

    await pressResult(page, 'passed');
    await expectAnnounced(page, /Saved: Passed\./);
    await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
      STATUS.en.passed,
    );
    await expectNoHorizontalScroll(page, 'recorded');
    await shot(page, 'phone-recorded');

    await attach(page, 'phone-proof.png', 'ready');
    await expect(page.locator('[data-file-state]').first()).toContainText(words.filesReady);
    await expectNoHorizontalScroll(page, 'attached');
    await shot(page, 'phone-attached');
    await pressResult(page, 'failed');
    await expectAnnounced(page, /Saved: Failed\./);
    await expect(page.locator('[data-linked-file]')).toHaveCount(1);
    await shot(page, 'phone-recorded-with-file');

    await page.locator('[data-back]').click();
    await expect(page.locator('[data-close-run]')).toBeVisible();
    await openClose(page);
    await expectNoHorizontalScroll(page, 'close dialog');
    await shot(page, 'phone-close-dialog');
    await page.locator('[data-close-confirm]').click();
    await expect(page.locator('[data-receipt-heading]')).toBeVisible();
    await expectAnnounced(page, words.closeDone);
    await expectNoHorizontalScroll(page, 'receipt');
    await shot(page, 'phone-closed');
  });
});

for (const engine of ['chromium', 'webkit'] as const) {
  test(`requirement Links cases read as record cards at 1440 in ${engine}`, async ({
    browser,
  }, testInfo) => {
    const installed = `${process.env['HOME'] ?? ''}/Library/Caches/ms-playwright/webkit-2388/pw_run.sh`;
    const owned =
      engine === 'webkit'
        ? await webkit.launch({
            channel: undefined,
            ...(existsSync(installed) ? { executablePath: installed } : {}),
          })
        : undefined;
    const context = await (owned ?? browser).newContext({
      baseURL: fixturesBaseUrl(),
      viewport: { width: 1440, height: 900 },
      bypassCSP: true,
    });
    try {
      const page = await context.newPage();
      await page.goto(
        localePath(
          'en',
          `${PROJECT_PATH}/authoring/requirements/${REQUIREMENT_WITH_CASES}?panel=links`,
        ),
      );
      const table = page.locator('app-requirement-links app-data-table').nth(1);
      await expect(table).toBeVisible();
      // Seven columns do not fit the 800px pane, so both engines reflow to one card per case.
      await expect(table.locator('.eg-table-record').first()).toBeVisible();
      await expect(table.getByRole('columnheader')).toHaveCount(0);
      const measured = await table.evaluate((root) => ({
        pane: Math.round(root.getBoundingClientRect().width),
        facts: [...(root.querySelector('.eg-table-record')?.querySelectorAll('dt') ?? [])].map(
          (term) => (term.textContent ?? '').trim(),
        ),
        caseText: [...root.querySelectorAll('.links-case-text')].map((text) =>
          Math.round(text.getBoundingClientRect().width),
        ),
        scroll: root.scrollWidth - root.clientWidth,
      }));
      await testInfo.attach(`links-cards-${engine}`, {
        body: JSON.stringify(measured, null, 2),
        contentType: 'application/json',
      });
      await page.screenshot({
        path: `${shotsDir()}/links-case-table-1440-${engine}.png`,
        fullPage: true,
      });
      expect(measured.facts.slice(0, 2), `${engine}: the title follows the code`).toEqual([
        'Code',
        'Title',
      ]);
      expect(measured.caseText.length).toBeGreaterThan(0);
      for (const width of measured.caseText) {
        expect(width, `${engine}: a text fact keeps its 12rem floor`).toBeGreaterThanOrEqual(190);
      }
      expect(measured.scroll, `${engine}: the cards fit their pane at 1440`).toBeLessThanOrEqual(0);
    } finally {
      await context.close();
      await owned?.close();
    }
  });
}
