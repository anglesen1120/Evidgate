import type { ManualRunDetailDto } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { refused, setupBuilder } from './report-builder.testing';

const RUN = '0b1f3c2a-9d4e-4a7b-8c11-2f6d5e8a9c10';

const run = (extra: Partial<ManualRunDetailDto> = {}): ManualRunDetailDto => ({
  run_id: RUN,
  project_id: 'p1',
  name: 'Sprint 12 regression',
  build_label: '1.4.0',
  state: 'closed',
  environment_revision_id: null,
  release_id: null,
  case_count: 0,
  counts: { total: 0, passed: 0, failed: 0, blocked: 0, skipped: 0, not_executed: 0 },
  created_at: '2026-12-20T09:00:00Z',
  closed_at: '2026-12-21T09:00:00Z',
  manual_evidence_revision_id: null,
  content_hash: null,
  cases: [],
  next_cursor: null,
  ...extra,
});

const url = (runId: string): string => `/reports/new?manual_run_id=${runId}`;

describe('ReportBuilderPage for one manual run', () => {
  provideLayoutTestStubs();
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => vi.useRealTimers());

  it('names the closed run in a fixed scope and sends exactly that run id', async () => {
    const { page, reports, manualRuns, tree, advance } = await setupBuilder({
      url: url(RUN),
      manualRun: () => Promise.resolve(run()),
    });
    await advance(0);

    expect(await page.text('[data-run-scope]')).toContain('Manual run');
    expect(await page.text('[data-run-name]')).toContain('Sprint 12 regression');
    expect(await page.exists('#report-builder-scope[hlmSelectTrigger], app-report-picker')).toBe(
      false,
    );
    expect(manualRuns.get).toHaveBeenCalledWith(RUN, { limit: 1 }, expect.any(AbortSignal));

    await page.click('[data-create]');
    await advance(0);
    expect(reports.createReport.mock.calls[0]?.[1]).toMatchObject({
      scope_kind: 'manual_run',
      selected_ids: [RUN],
    });
    expect(tree.listTree).not.toHaveBeenCalled();
  });

  it.each([
    ['a still-open run', () => Promise.resolve(run({ state: 'open' })), 'still open'],
    [
      'a run of another project',
      () => Promise.resolve(run({ project_id: 'p2' })),
      'No manual run with this ID in this project.',
    ],
    [
      'an unknown run',
      () => Promise.reject(refused({ kind: 'not_found', status: 404 })),
      'No manual run with this ID in this project.',
    ],
    [
      'a run the role cannot read',
      () => Promise.reject(refused({ kind: 'forbidden', status: 403 })),
      'Your role cannot read this manual run.',
    ],
  ])('says why %s cannot be reported and offers no submit', async (_case, manualRun, words) => {
    const { page, reports, advance } = await setupBuilder({ url: url(RUN), manualRun });
    await advance(0);

    expect(await page.text('[data-run-state]')).toContain(words);
    expect(await page.exists('[data-create]')).toBe(false);
    expect(reports.createReport).not.toHaveBeenCalled();
  });

  it('leads from a still-open run back to its page', async () => {
    const { advance } = await setupBuilder({
      url: url(RUN),
      manualRun: () => Promise.resolve(run({ state: 'open' })),
    });
    await advance(0);

    expect(document.querySelector('[data-run-back]')?.getAttribute('href')).toMatch(
      new RegExp(`/projects/[^/]+/authoring/manual-runs/${RUN}$`),
    );
  });

  it.each(['not-a-run', ''])('reads nothing for the malformed id "%s"', async (runId) => {
    const { page, manualRuns, advance } = await setupBuilder({ url: url(runId) });
    await advance(0);

    expect(await page.text('[data-run-state]')).toContain(
      'This address does not name a manual run.',
    );
    expect(await page.exists('[data-create]')).toBe(false);
    expect(manualRuns.get).not.toHaveBeenCalled();
  });

  it('withholds the submit while the run is read', async () => {
    const { page } = await setupBuilder({ url: url(RUN), manualRun: () => new Promise(() => {}) });

    expect(await page.text('[data-run-state]')).toContain('Reading the manual run');
    expect(await page.exists('[data-create]')).toBe(false);
  });

  it('retries a failed read and then offers the submit', async () => {
    let reads = 0;
    const { page, advance } = await setupBuilder({
      url: url(RUN),
      manualRun: () => {
        reads += 1;
        return reads === 1
          ? Promise.reject(refused({ kind: 'network', status: 0, retryable: true }))
          : Promise.resolve(run());
      },
    });
    await advance(0);
    expect(await page.exists('[data-create]')).toBe(false);

    await page.click('[data-run-state] button');
    await advance(0);
    expect(await page.exists('[data-create]')).toBe(true);
  });
});
