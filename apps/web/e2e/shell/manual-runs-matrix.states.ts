// Every screen state the manual-run walk drives.
import { expect } from '@playwright/test';
import {
  grant,
  installUploads,
  manualPath,
  newRunPath,
  RUN,
  runPath,
  variant,
  withReleases,
  WORDS,
} from './manual-runs.support';
import { localePath, withVariants } from './support';
import {
  closeState,
  createState,
  fileState,
  fillCreate,
  go,
  listState,
  recordState,
  releasePath,
  REQUIREMENT_WITH_CASES,
  runState,
  summaryState,
  UNKNOWN_NODE,
  WRITE,
  attach,
  pressResult,
  type State,
} from './manual-runs-matrix.support';

export const STATES: readonly State[] = [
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
  createState(
    'create-release-open',
    WRITE,
    '[role="option"]',
    (page) => page.locator('#manual-run-release').click(),
    withReleases,
  ),
  createState(
    'create-release-chosen',
    WRITE,
    '#manual-run-release:has-text("Storefront release")',
    async (page) => {
      await page.locator('#manual-run-release').click();
      await page.getByRole('option', { name: /^Storefront release/ }).click();
    },
    withReleases,
  ),
  createState(
    'create-release-unavailable',
    [...WRITE, variant('listReleases', 'unavailable')],
    'app-manual-run-release-picker app-request-state',
    undefined,
    withReleases,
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
      await page.goto(withReleases(runPath('en', RUN.open, WRITE)));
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
