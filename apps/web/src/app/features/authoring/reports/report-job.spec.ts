import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { deferred, job, refused, setupBuilder } from './report-builder.testing';

describe('report job progress', () => {
  provideLayoutTestStubs();
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => vi.useRealTimers());

  const following = { url: '/reports/new?job=j1' };

  /** A failed job whose draft is kept, so its card offers "Try again". */
  async function failedWithDraft() {
    const built = await setupBuilder({
      jobs: [job('failed', { failure_reason: 'build_failed' })],
    });
    await built.page.click('#report-pick-n3');
    await built.page.click('[data-create]');
    await built.advance(0);
    return built;
  }

  it('stays on the card, marked busy, when Try again is pressed during a pending retry', async () => {
    const { page, reports, advance } = await failedWithDraft();
    reports.createReport.mockReturnValueOnce(deferred<{ job_id: string }>().promise);
    await page.click('[data-try-again]');
    await page.click('[data-try-again]');
    await advance(0);

    expect(reports.createReport).toHaveBeenCalledTimes(2);
    expect(await page.form()).toBeNull();
    expect(await page.attribute('[data-try-again]', 'aria-busy')).toBe('true');
    expect(await page.attribute('[data-try-again]', 'aria-disabled')).toBe('true');
  });

  it('does not navigate when the page is left during a pending retry', async () => {
    const { page, reports } = await failedWithDraft();
    const answer = deferred<{ job_id: string }>();
    reports.createReport.mockReturnValueOnce(answer.promise);
    await page.click('[data-try-again]');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');
    TestBed.resetTestingModule();
    answer.resolve({ job_id: 'j2' });
    await vi.advanceTimersByTimeAsync(0);

    expect(navigate).not.toHaveBeenCalled();
  });

  it('shows the form with the refusal when a retry is refused', async () => {
    const { page, reports, advance } = await failedWithDraft();
    reports.createReport.mockRejectedValueOnce(refused({ kind: 'csrf_failed', status: 403 }));
    await page.click('[data-try-again]');
    await advance(0);

    expect(await (await page.failure())!.text()).toContain('security check expired');
  });

  it('sends no retry when the viewport no longer allows a mutation', async () => {
    const { page, reports, advance } = await failedWithDraft();
    vi.spyOn(TestBed.inject(NarrowMutationPolicy), 'allowsMutation').mockReturnValue(false);
    await page.click('[data-try-again]');
    await advance(0);

    expect(reports.createReport).toHaveBeenCalledTimes(1);
    expect(await page.form()).toBeNull();
  });

  it('polls every 2 s, every 10 s after 30 s, and stops after five minutes', async () => {
    const { page, reports, advance } = await setupBuilder({ ...following, jobs: [job('running')] });
    await advance(0);
    await advance(30_000);
    expect(reports.getJob).toHaveBeenCalledTimes(16);
    await advance(20_000);
    expect(reports.getJob).toHaveBeenCalledTimes(18);
    await advance(230_000);
    expect(await (await page.jobState())!.text()).not.toContain('Still working');
    await advance(30_000);

    const stopped = reports.getJob.mock.calls.length;
    expect(await (await page.jobState())!.text()).toContain('Still working');
    await advance(60_000);
    expect(reports.getJob).toHaveBeenCalledTimes(stopped);
    await page.click('[data-check-again]');
    await advance(0);
    expect(reports.getJob).toHaveBeenCalledTimes(stopped + 1);
    expect(await (await page.jobState())!.text()).toContain('Building the report');
  });

  it('shows a too-large failure with no open or download and returns to the kept draft', async () => {
    const { page, advance } = await setupBuilder({
      jobs: [job('failed', { failure_reason: 'report_too_large' })],
    });
    await page.click('#report-pick-n3');
    await page.click('[data-create]');
    await advance(0);
    expect(await (await page.jobState())!.text()).toContain('Select fewer items or sections.');
    expect(await page.open()).toBeNull();
    expect(await page.downloads()).toHaveLength(0);

    await page.click('[data-change]');
    await advance(0);
    expect(await page.text('[data-selected-count]')).toContain('1 selected');
  });

  it('resends the draft under a new key after a build failure', async () => {
    const { page, reports, advance } = await setupBuilder({
      jobs: [job('failed', { failure_reason: 'build_failed' })],
    });
    await page.click('#report-pick-n3');
    await page.click('[data-create]');
    await advance(0);
    expect(await (await page.jobState())!.text()).toContain('could not be built');
    expect(await page.open()).toBeNull();
    expect(await page.downloads()).toHaveLength(0);

    await page.click('[data-try-again]');
    await advance(0);
    const [first, second] = reports.createReport.mock.calls;
    expect(second?.[1]).toEqual(first?.[1]);
    expect(second?.[2]).not.toBe(first?.[2]);
  });

  it('offers a new report, not a retry, for a failed job reached by its URL', async () => {
    const { page, advance } = await setupBuilder({
      ...following,
      jobs: [job('failed', { failure_reason: 'build_failed' })],
    });
    await advance(0);

    expect(await page.exists('[data-try-again]')).toBe(false);
    await page.click('[data-new]');
    await advance(0);
    expect(await page.form()).not.toBeNull();
  });

  it('keeps the last state when a poll fails and checks again on request', async () => {
    const { page, reports, advance } = await setupBuilder({ ...following, jobs: [job('retry')] });
    await advance(0);
    reports.getJob.mockRejectedValueOnce(refused({ kind: 'network', status: 0, retryable: true }));
    await advance(2_000);

    expect(await (await page.pollError())!.text()).toContain('Cannot check the job');
    expect(await (await page.jobState())!.text()).toContain('trying again automatically');
    const polls = reports.getJob.mock.calls.length;
    await advance(30_000);
    expect(reports.getJob).toHaveBeenCalledTimes(polls);
    await page.click('[data-poll-error] button');
    await advance(0);
    expect(await page.pollError()).toBeNull();
  });

  it('waits out Retry-After before it polls a busy server again', async () => {
    const { reports, advance } = await setupBuilder({ ...following, jobs: [job('running')] });
    await advance(0);
    reports.getJob.mockRejectedValueOnce(
      refused({ kind: 'unavailable', status: 503, retryable: true, retryAfterSeconds: 20 }),
    );
    await advance(2_000);
    const polls = reports.getJob.mock.calls.length;
    await advance(19_000);
    expect(reports.getJob).toHaveBeenCalledTimes(polls);
    await advance(1_000);
    expect(reports.getJob).toHaveBeenCalledTimes(polls + 1);
  });

  it.each([
    ['not_found', 404, 'notFound'],
    ['forbidden', 403, 'forbidden'],
  ] as const)('shows the %s state for a job the caller cannot read', async (kind, status, name) => {
    const { page, reports, advance } = await setupBuilder();
    reports.getJob.mockRejectedValue(refused({ kind, status }));
    await page.click('#report-pick-n3');
    await page.click('[data-create]');
    await advance(0);

    expect(await page[name]()).not.toBeNull();
  });

  it('stops polling without a local panel when the session has expired', async () => {
    const { page, reports, advance } = await setupBuilder({ ...following, jobs: [job('running')] });
    await advance(0);
    reports.getJob.mockRejectedValueOnce(refused({ kind: 'unauthenticated', status: 401 }));
    await advance(2_000);
    const polls = reports.getJob.mock.calls.length;
    await advance(60_000);

    expect(reports.getJob).toHaveBeenCalledTimes(polls);
    expect(await page.pollError()).toBeNull();
    expect(await (await page.jobState())!.text()).toContain('Building the report');
  });

  it('stops polling when the page is left', async () => {
    const { reports, advance } = await setupBuilder({ ...following, jobs: [job('running')] });
    await advance(0);
    const polls = reports.getJob.mock.calls.length;
    TestBed.resetTestingModule();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(reports.getJob).toHaveBeenCalledTimes(polls);
  });
});
