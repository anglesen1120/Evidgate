import type { ReleaseDetail } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { refused, setupBuilder, type SetupOptions } from './report-builder.testing';

const RELEASE = '0b1f3c2a-9d4e-4a7b-8c11-2f6d5e8a9c10';
const GRANTS = ['authoring:read', 'authoring:write', 'decision:read'];
const RELEASE_SECTIONS = [
  'test_plan',
  'test_cases',
  'traceability',
  'execution',
  'automated_results',
];

const release = (extra: Partial<ReleaseDetail> = {}): ReleaseDetail => ({
  release_id: RELEASE,
  project_id: 'p1',
  name: 'Storefront 1.4',
  state: 'active',
  created_by: 'user:u1',
  created_at: '2026-12-20T09:00:00Z',
  version: 2,
  components: [],
  bound_runs: [],
  ...extra,
});

async function releaseForm(options: SetupOptions = {}) {
  const setup = await setupBuilder({
    permissions: GRANTS,
    release: () => Promise.resolve(release()),
    ...options,
  });
  await setup.advance(0);
  await setup.page.chooseScope('release');
  await setup.advance(0);
  const check = async (id: string): Promise<void> => {
    await setup.page.type('#report-builder-selection', id);
    await setup.page.click('app-manual-run-reference-field [data-check]');
    await setup.advance(0);
  };
  const submit = async (): Promise<void> => {
    await setup.page.click('[data-create]');
    await setup.advance(0);
  };
  return { ...setup, check, submit };
}

describe('ReportBuilderPage for a release', () => {
  provideLayoutTestStubs();
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => vi.useRealTimers());

  it('checks the typed release and sends it with the automated results', async () => {
    const { page, reports, releases, tree, check, submit } = await releaseForm();

    expect(await page.text('[data-release-note]')).toContain('not full requirement coverage');
    expect(await page.exists('app-report-picker')).toBe(false);

    await check(` ${RELEASE} `);
    expect(releases.get).toHaveBeenCalledWith(RELEASE);
    expect(await page.text('[data-check-result]')).toBe('Storefront 1.4 · Active');

    await submit();
    expect(reports.createReport.mock.calls[0]?.[1]).toMatchObject({
      scope_kind: 'release',
      selected_ids: [RELEASE],
      sections: RELEASE_SECTIONS,
    });
    expect(tree.listTree).toHaveBeenCalledTimes(1);
  });

  it('offers automated results for a release only and drops them with the scope', async () => {
    const { page, reports, advance, submit } = await releaseForm();
    expect(await page.exists('#report-section-automated_results')).toBe(true);

    await page.chooseScope('feature_nodes');
    await advance(0);
    expect(await page.exists('#report-section-automated_results')).toBe(false);

    await page.click('#report-pick-n3');
    await submit();
    expect(reports.createReport.mock.calls[0]?.[1].sections).toEqual(RELEASE_SECTIONS.slice(0, 4));
  });

  it.each([
    ['', 'Enter a release ID.'],
    ['release-14', 'Enter a valid ID.'],
  ])('sends nothing for the release id "%s"', async (id, words) => {
    const { page, reports, advance, submit } = await releaseForm();

    await page.type('#report-builder-selection', id);
    await submit();
    await advance(0);

    expect(await page.text('#report-builder-selection-error')).toBe(words);
    expect(reports.createReport).not.toHaveBeenCalled();
  });

  it.each([
    ['unknown_selection', 'No release with this ID in this project.'],
    ['release_not_active', 'This release is not active yet.'],
    ['out_of_range', 'A release report takes exactly one release.'],
  ])('explains %s under the release field and reads it again', async (reason, words) => {
    const { page, reports, releases, advance, check, submit } = await releaseForm();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'validation', status: 422, details: [{ path: '/selected_ids', reason }] }),
    );
    await check(RELEASE);

    await submit();
    await advance(0);

    expect(await page.text('#report-builder-selection-error')).toContain(words);
    expect(await page.attribute('#report-builder-selection', 'aria-invalid')).toBe('true');
    expect(releases.get).toHaveBeenCalledTimes(reason === 'out_of_range' ? 1 : 2);
  });

  it('says a refused release once and names the field in the summary', async () => {
    const { page, reports, advance, check, submit } = await releaseForm({
      release: () => Promise.resolve(release({ state: 'draft' })),
    });
    reports.createReport.mockRejectedValueOnce(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/selected_ids', reason: 'release_not_active' }],
      }),
    );
    await check(RELEASE);

    await submit();
    await advance(0);

    expect(await page.text('[data-check-result]')).toBe('');
    expect(await page.attribute('#report-builder-selection', 'aria-invalid')).toBe('true');
    expect(await page.attribute('#report-builder-selection', 'aria-describedby')).toBe(
      'report-builder-selection-error',
    );
    expect(await page.text('#report-builder-errors')).toContain('Release ID: This release');
  });

  it.each([
    ['a draft release', release({ state: 'draft' }), 'A draft release cannot be reported.'],
    [
      'a release of another project',
      release({ project_id: 'p2' }),
      'Nothing with this ID in this project.',
    ],
  ])('names %s at the check', async (_case, answer, words) => {
    const { page, check } = await releaseForm({ release: () => Promise.resolve(answer) });

    await check(RELEASE);

    expect(await page.text('[data-check-result]')).toContain(words);
  });

  it('does not offer the release scope without decision:read', async () => {
    const { page, advance } = await setupBuilder();
    await advance(0);

    await page.click('#report-builder-scope');

    expect(document.querySelector('hlm-select-item[value="requirements"]')).not.toBeNull();
    expect(document.querySelector('hlm-select-item[value="release"]')).toBeNull();
  });
});
