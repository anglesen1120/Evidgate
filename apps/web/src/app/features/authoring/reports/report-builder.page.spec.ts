import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { deferred, job, refused, setupBuilder } from './report-builder.testing';

describe('ReportBuilderPage', () => {
  provideLayoutTestStubs();
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => vi.useRealTimers());

  async function pickNode(page: Awaited<ReturnType<typeof setupBuilder>>['page']) {
    await page.click('#report-pick-n3');
  }

  it('sends only the top-most feature nodes and follows the job to an Open link', async () => {
    const { page, reports, advance } = await setupBuilder({
      jobs: [job('pending'), job('running'), job('complete')],
    });
    await page.click('[data-expand="n1"]');
    await page.click('#report-pick-n2');
    await page.click('#report-pick-n1');
    expect(await page.text('[data-selected-count]')).toContain('1 selected');
    expect(await page.attribute('#report-pick-n2', 'data-disabled')).not.toBeNull();

    await page.type('#report-builder-strategy', 'Smoke');
    await page.click('[data-create]');
    await advance(0);

    expect(reports.createReport).toHaveBeenCalledWith(
      'p1',
      {
        scope_kind: 'feature_nodes',
        selected_ids: ['n1'],
        sections: ['test_plan', 'test_cases', 'traceability', 'execution'],
        language: 'en',
        strategy: 'Smoke',
        environment: null,
      },
      expect.any(String),
      expect.any(AbortSignal),
    );
    expect(await (await page.jobState())!.text()).toContain('Waiting to start');
    expect(await (await page.heading())!.isFocused()).toBe(true);
    await advance(2_000);
    expect(await (await page.jobState())!.text()).toContain('Building the report');
    expect(await page.open()).toBeNull();
    await advance(2_000);
    expect(await (await page.open())!.getAttribute('href')).toBe(
      '/orgs/o1/projects/p1/authoring/reports/r1',
    );
    await advance(60_000);
    expect(reports.getJob).toHaveBeenCalledTimes(3);
  });

  it('sends the ticked requirements and the chosen sections only', async () => {
    const { page, reports, advance } = await setupBuilder();
    await page.chooseScope('requirements');
    await advance(0);
    expect(await page.exists('[data-children-note]')).toBe(true);
    await page.click('#report-pick-q2');
    await page.click('#report-section-execution');
    await page.click('[data-create]');
    await advance(0);

    expect(reports.createReport.mock.calls[0]?.[1]).toEqual({
      scope_kind: 'requirements',
      selected_ids: ['q2'],
      sections: ['test_plan', 'test_cases', 'traceability'],
      language: 'en',
      strategy: null,
      environment: null,
    });
    expect(await (await page.open())!.getAttribute('href')).toContain('/authoring/reports/r1');
  });

  it('refuses an empty form before any request and moves focus to the summary', async () => {
    const { page, reports } = await setupBuilder();
    for (const section of ['test_plan', 'test_cases', 'traceability', 'execution']) {
      await page.click('#report-section-' + section);
    }
    await page.click('[data-create]');

    const summary = await page.summary();
    expect(await summary!.text()).toContain('Select at least one item.');
    expect(await summary!.text()).toContain('Select at least one section.');
    expect(await summary!.isFocused()).toBe(true);
    expect(reports.createReport).not.toHaveBeenCalled();
  });

  it.each(['strategy', 'environment'])('limits %s to 2000 code points', async (field) => {
    const { page, reports } = await setupBuilder();
    await pickNode(page);
    await page.type('#report-builder-' + field, '😀😀');
    expect(await page.text(`[data-count="${field}"]`)).toContain('2 / 2000');
    await page.type('#report-builder-' + field, '😀'.repeat(3) + 'x'.repeat(1998));
    await page.click('[data-create]');
    expect(await (await page.summary())!.text()).toContain('Use at most 2000 characters.');
    expect(reports.createReport).not.toHaveBeenCalled();

    await page.type('#report-builder-' + field, '😀'.repeat(2000));
    await page.click('[data-create]');
    expect(reports.createReport).toHaveBeenCalledTimes(1);
  });

  it('keeps the key on a network retry and mints a new one when the draft changes', async () => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValue(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);
    expect(await (await page.failure())!.text()).toContain('could not be reached');
    await page.click('[data-create]');
    await advance(0);
    await page.type('#report-builder-strategy', 'changed');
    await page.click('[data-create]');
    await advance(0);

    const keys = reports.createReport.mock.calls.map((call) => call[2]);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[0]);
    expect(await page.text('[data-selected-count]')).toContain('1 selected');
  });

  it('guards the submit until the Retry-After of a 429 has passed', async () => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'rate_limited', status: 429, retryable: true, retryAfterSeconds: 5 }),
    );
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);
    expect(await page.retryPanel()).not.toBeNull();
    expect(await (await page.create()).getAttribute('aria-disabled')).toBe('true');
    await page.click('[data-create]');
    expect(reports.createReport).toHaveBeenCalledTimes(1);
    await advance(5_000);
    await page.click('[data-create]');
    await advance(0);

    expect(reports.createReport).toHaveBeenCalledTimes(2);
    expect(reports.createReport.mock.calls[1]?.[2]).toBe(reports.createReport.mock.calls[0]?.[2]);
  });

  it('clears the selection and reads the list again when the server no longer knows it', async () => {
    const { page, reports, tree, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/selected_ids', reason: 'unknown_selection' }],
      }),
    );
    await pickNode(page);
    const reads = tree.listTree.mock.calls.length;
    await page.click('[data-create]');
    await advance(0);

    expect(await (await page.summary())!.text()).toContain('Some selected items no longer exist.');
    expect(await page.text('[data-selected-count]')).toContain('0 selected');
    expect(tree.listTree.mock.calls.length).toBe(reads + 1);
    expect(reports.createReport).toHaveBeenCalledTimes(1);
  });

  it('reloads the submitted scope after the scope changed during the request', async () => {
    const { page, reports, tree, requirements, advance } = await setupBuilder();
    const answer = deferred<{ job_id: string }>();
    reports.createReport.mockReturnValueOnce(answer.promise);
    await pickNode(page);
    await page.click('[data-create]');
    await page.chooseScope('requirements');
    await advance(0);
    await page.click('#report-pick-q2');
    const reads = tree.listTree.mock.calls.length;
    answer.reject(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/selected_ids', reason: 'unknown_selection' }],
      }),
    );
    await advance(0);

    expect(tree.listTree.mock.calls.length).toBe(reads + 1);
    expect(requirements.listRequirements).toHaveBeenCalledTimes(1);
    await page.chooseScope('requirements');
    expect(await page.text('[data-selected-count]')).toContain('1 selected');
  });

  it('shows a refused selection under the submitted scope, not the one picked since', async () => {
    const { page, reports, advance } = await setupBuilder();
    const answer = deferred<{ job_id: string }>();
    reports.createReport.mockReturnValueOnce(answer.promise);
    await pickNode(page);
    await page.click('[data-create]');
    await page.chooseScope('requirements');
    await advance(0);
    answer.reject(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/selected_ids', reason: 'unknown_selection' }],
      }),
    );
    await advance(0);

    expect(await page.text('#report-builder-scope')).not.toContain('Requirements');
    expect(await page.text('app-report-picker')).toContain('no longer exist');
  });

  it('explains a request the report queue cannot take, with nothing to press again', async () => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'validation', status: 422, details: [{ path: '/', reason: 'too_large' }] }),
    );
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);

    expect(await (await page.failure())!.text()).toContain('Request too large.');
    expect(await page.exists('[data-submit-failure] button')).toBe(false);
  });

  it.each([
    ['/scope_kind', 'unsupported_scope', 'This scope cannot be reported.'],
    ['/sections/0', 'unsupported_section', 'A selected section is not available.'],
  ])('names the field of a %s refusal', async (path, reason, message) => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'validation', status: 422, details: [{ path, reason }] }),
    );
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);

    const summary = await page.summary();
    expect(await summary!.text()).toContain(message);
    expect(await summary!.isFocused()).toBe(true);
  });

  it.each([
    ['payload_too_large', 413, 'Request too large.'],
    ['idempotency_conflict', 409, 'Submit again.'],
    ['csrf_failed', 403, 'security check expired'],
    ['unexpected', 500, 'Request id: req-1'],
    ['unavailable', 503, 'Request id: req-1'],
  ] as const)('explains a %s refusal and keeps the draft', async (kind, status, message) => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(refused({ kind, status }));
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);

    expect(await (await page.failure())!.text()).toContain(message);
    expect(await page.text('[data-selected-count]')).toContain('1 selected');
  });

  it('shows the forbidden state after a 403 on submit', async () => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(refused({ kind: 'forbidden', status: 403 }));
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);

    expect(await page.forbidden()).not.toBeNull();
    expect(await page.form()).toBeNull();
  });

  it('shows the not-found state after a 404 on submit', async () => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(refused({ kind: 'not_found', status: 404 }));
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);

    expect(await page.notFound()).not.toBeNull();
    expect(await page.form()).toBeNull();
  });

  it('leaves an expired session to sign-in and keeps the draft', async () => {
    const { page, reports, advance } = await setupBuilder();
    reports.createReport.mockRejectedValueOnce(refused({ kind: 'unauthenticated', status: 401 }));
    await pickNode(page);
    await page.click('[data-create]');
    await advance(0);

    expect(await page.failure()).toBeNull();
    expect(await page.forbidden()).toBeNull();
    expect(await page.text('[data-selected-count]')).toContain('1 selected');
    expect(await (await page.create()).getAttribute('aria-disabled')).toBe('false');
  });

  it('announces the selection size, then each job state', async () => {
    const { page, advance } = await setupBuilder({ jobs: [job('running'), job('complete')] });
    await pickNode(page);
    await advance(0);
    expect(await (await page.announcement()).text()).toContain('1 selected');
    await page.click('[data-create]');
    await advance(0);
    expect(await (await page.announcement()).text()).toBe('Building the report');
    await advance(2_000);
    expect(await (await page.announcement()).text()).toBe('The report is ready');
  });

  it('offers no create form without authoring:write', async () => {
    const reader = await setupBuilder({ permissions: ['authoring:read'] });
    expect(await reader.page.forbidden()).not.toBeNull();
    expect(await reader.page.form()).toBeNull();
    expect(reader.tree.listTree).not.toHaveBeenCalled();
  });

  it('shows progress to a reader without mutation buttons', async () => {
    const { page, advance } = await setupBuilder({
      permissions: ['authoring:read'],
      url: '/reports/new?job=j1',
      jobs: [job('failed', { failure_reason: 'build_failed' })],
    });
    await advance(0);

    expect(await (await page.jobState())!.text()).toContain('could not be built');
    expect(await page.exists('[data-new], [data-try-again]')).toBe(false);
  });

  it('keeps the form off a narrow screen and shows the desktop notice', async () => {
    const { page, desktop, advance } = await setupBuilder({ desktop: false });
    expect(await page.form()).toBeNull();
    expect(await page.desktopNotice()).not.toBeNull();
    desktop.set(true);
    await advance(0);
    expect(await page.form()).not.toBeNull();
  });
});
