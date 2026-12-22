// Boundaries of the test-report screens: hostile payloads, double submit, Retry-After waits,
// project switches and route changes during polling and downloads.
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type {
  CreateTestReportRequest,
  TestReportDetailDto,
  TestReportJobAcceptedDto,
  TestReportJobDto,
} from '@evidgate/sdk';
import type { ReportFile, ReportsDataService } from '../../../core/data/reports-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { job, refused } from './report-builder.testing';
import { parseReportDocument } from '../../../shared/ui/report-document/report-document';
import { basePayload } from '../../../shared/ui/report-document/report-document.testing';
import {
  A,
  B,
  deferred,
  detailOf,
  fileOf,
  mountBuilder,
  mountView,
  VIEW,
  ViewHarness,
} from './report-qa.testing';

provideLayoutTestStubs();

function repeatFirstSection(payload: Record<string, unknown>): void {
  const sections = payload['sections'] as Record<string, unknown>[];
  sections.push(structuredClone(sections[0]!));
}

describe('parseReportDocument hostile shapes', () => {
  it.each(['__proto__', 'constructor', 'toString', 'hasOwnProperty'])(
    'refuses %s in place of a section id',
    (id) => {
      const payload = basePayload();
      const sections = payload['sections'] as Record<string, unknown>[];
      sections[0] = { ...sections[0], id };
      expect(parseReportDocument(payload)).toBeNull();
    },
  );

  it('ignores own __proto__ and constructor members parsed from raw JSON without polluting prototypes', () => {
    const raw = JSON.stringify(basePayload()).replace(
      '"schema_version":1',
      '"__proto__":{"polluted":"yes"},"constructor":{"prototype":{"polluted":"yes"}},"schema_version":1',
    );
    const parsed: unknown = JSON.parse(raw);
    const document = parseReportDocument(parsed);
    expect(document).not.toBeNull();
    expect(document?.sections).toHaveLength(4);
    expect(({} as Record<string, unknown>)['polluted']).toBeUndefined();
    expect(Object.prototype.hasOwnProperty.call(Object.prototype, 'polluted')).toBe(false);
  });

  it('tolerates unknown extra members at the root, section and block levels like the C# mapper', () => {
    const payload = basePayload();
    payload['future_member'] = { anything: true };
    const sections = payload['sections'] as Record<string, unknown>[];
    sections[0] = { ...sections[0], extra: 1 };
    const planData = sections[0]['data'] as Record<string, unknown>;
    planData['unknown_child'] = [1, 2, 3];
    expect(parseReportDocument(payload)).not.toBeNull();
  });

  it('refuses a snapshot that repeats a section id', () => {
    const payload = basePayload();
    repeatFirstSection(payload);
    expect(parseReportDocument(payload)).toBeNull();
  });
});

describe('ReportBuilderPage boundaries', () => {
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('sends one create request when Create is pressed twice and the form resubmitted while pending', async () => {
    const created = deferred<TestReportJobAcceptedDto>();
    const create = vi.fn<ReportsDataService['createReport']>(() => created.promise);
    const { page, router, reports, advance } = await mountBuilder({ create });
    await page.click('#report-pick-n3');
    await page.click('[data-create]');

    expect(await page.attribute('[data-create]', 'aria-busy')).toBe('true');
    expect(await page.attribute('[data-create]', 'aria-disabled')).toBe('true');
    await page.click('[data-create]');
    const form = (router.fixture.nativeElement as HTMLElement).querySelector('form');
    form?.dispatchEvent(new Event('submit', { cancelable: true }));
    expect(reports.createReport).toHaveBeenCalledTimes(1);

    created.resolve({ job_id: 'j1' });
    await advance(0);
    expect(reports.getJob).toHaveBeenCalledWith('p1', 'j1', expect.anything());
    expect(await page.exists('[data-job-state]')).toBe(true);
    expect(await page.exists('app-report-builder-form')).toBe(false);
  });

  it('mints a new key after a 409 idempotency_conflict and labels the action Submit again', async () => {
    const { page, reports, advance } = await mountBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'idempotency_conflict', status: 409, retryable: false }),
    );
    await page.click('#report-pick-n3');
    await page.click('[data-create]');
    await advance(0);
    expect(await page.text('[data-submit-failure]')).toContain('Submit again');

    await page.click('[data-create]');
    await advance(0);
    const [first, second] = reports.createReport.mock.calls;
    expect(second?.[2]).not.toBe(first?.[2]);
  });

  it('guards Create for a 503 Retry-After and reuses the key once the wait ends', async () => {
    const { page, reports, advance } = await mountBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'unavailable', status: 503, retryable: true, retryAfterSeconds: 3 }),
    );
    await page.click('#report-pick-n3');
    await page.click('[data-create]');
    await advance(0);
    expect(await page.retryPanel()).not.toBeNull();

    await page.click('[data-create]');
    expect(reports.createReport).toHaveBeenCalledTimes(1);
    await advance(2_999);
    await page.click('[data-create]');
    expect(reports.createReport).toHaveBeenCalledTimes(1);
    await advance(1);
    await page.click('[data-create]');
    await advance(0);

    expect(reports.createReport).toHaveBeenCalledTimes(2);
    expect(reports.createReport.mock.calls[1]?.[2]).toBe(reports.createReport.mock.calls[0]?.[2]);
  });

  it('lets a 429 without Retry-After retry at once under the same key', async () => {
    const { page, reports, advance } = await mountBuilder();
    reports.createReport.mockRejectedValueOnce(
      refused({ kind: 'rate_limited', status: 429, retryable: true, retryAfterSeconds: null }),
    );
    await page.click('#report-pick-n3');
    await page.click('[data-create]');
    await advance(0);
    expect(await page.attribute('[data-create]', 'aria-disabled')).toBe('false');

    await page.click('[data-create]');
    await advance(0);
    expect(reports.createReport).toHaveBeenCalledTimes(2);
    expect(reports.createReport.mock.calls[1]?.[2]).toBe(reports.createReport.mock.calls[0]?.[2]);
  });

  it('drops the draft, aborts a pending create and reads the new project when the project switches', async () => {
    const project = signal<{ id: string } | undefined>({ id: 'p1' });
    let createSignal: AbortSignal | undefined;
    const created = deferred<TestReportJobAcceptedDto>();
    const create = vi.fn<ReportsDataService['createReport']>(
      (_projectId: string, _body: CreateTestReportRequest, _key: string, signal?: AbortSignal) => {
        createSignal = signal;
        return created.promise;
      },
    );
    const { page, router, reports, tree, advance } = await mountBuilder({
      project: () => project,
      create,
    });
    await page.click('#report-pick-n3');
    await page.type('#report-builder-strategy', 'Draft for p1');
    await page.click('[data-create]');
    await advance(0);
    expect(reports.createReport.mock.calls[0]?.[0]).toBe('p1');

    project.set({ id: 'p2' });
    await advance(0);
    await advance(0);
    expect(createSignal?.aborted).toBe(true);
    expect(tree.listTree).toHaveBeenCalledWith('p2', expect.anything(), expect.anything());
    expect(await page.text('[data-selected-count]')).toContain('0 selected');
    const strategy = (router.fixture.nativeElement as HTMLElement).querySelector(
      '#report-builder-strategy',
    );
    expect((strategy as HTMLTextAreaElement | null)?.value).toBe('');

    created.resolve({ job_id: 'j1' });
    await advance(0);
    expect(reports.getJob).not.toHaveBeenCalled();
    expect(TestBed.inject(Router).url).toBe('/reports/new');

    await page.click('#report-pick-n3');
    reports.createReport.mockResolvedValueOnce({ job_id: 'j2' });
    await page.click('[data-create]');
    await advance(0);
    expect(reports.createReport.mock.calls[1]?.[0]).toBe('p2');
    expect(reports.createReport.mock.calls[1]?.[2]).not.toBe(
      reports.createReport.mock.calls[0]?.[2],
    );
    expect(reports.getJob).toHaveBeenCalledWith('p2', 'j2', expect.anything());
  });

  it('shows the form for an empty job query parameter and never polls a job', async () => {
    const { page, reports, advance } = await mountBuilder({ url: '/reports/new?job=' });
    await advance(0);
    expect(await page.form()).not.toBeNull();
    expect(reports.getJob).not.toHaveBeenCalled();
  });

  it('follows a changed job id and stops polling once the job parameter is removed', async () => {
    const j1 = deferred<TestReportJobDto>();
    const getJob = vi.fn<ReportsDataService['getJob']>((_projectId, jobId) =>
      jobId === 'j1' ? j1.promise : Promise.resolve(job('running', { job_id: jobId })),
    );
    const { page, router, reports, advance } = await mountBuilder({
      url: '/reports/new?job=j1',
      getJob,
    });
    await advance(0);
    expect(reports.getJob).toHaveBeenLastCalledWith('p1', 'j1', expect.anything());

    await router.navigateByUrl('/reports/new?job=j2');
    await advance(0);
    expect(reports.getJob).toHaveBeenLastCalledWith('p1', 'j2', expect.anything());
    expect(await (await page.jobState())!.text()).toContain('Building the report');

    j1.resolve(job('complete', { job_id: 'j1', report_id: 'r-stale' }));
    await advance(0);
    expect(await page.open()).toBeNull();
    expect(await (await page.jobState())!.text()).toContain('Building the report');

    await router.navigateByUrl('/reports/new');
    await advance(0);
    expect(await page.form()).not.toBeNull();
    const polls = reports.getJob.mock.calls.length;
    await advance(60_000);
    expect(reports.getJob).toHaveBeenCalledTimes(polls);
  });
});

describe('ReportViewPage route boundaries', () => {
  const saved: string[] = [];

  beforeEach(() => {
    saved.length = 0;
    URL.createObjectURL = vi.fn(() => 'blob:report');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      if (this.download) saved.push(this.download);
    });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.resetTestingModule();
  });

  it('discards a download that resolves after the route moved to another report', async () => {
    const pending = deferred<ReportFile>();
    const downloadReport = vi.fn<ReportsDataService['downloadReport']>((_p, id, format) =>
      id === A ? pending.promise : Promise.resolve(fileOf(id, format)),
    );
    const { open, router, settle } = await mountView({ downloadReport });
    const page = await open(A);
    await (await page.download('xlsx')).click();
    expect(await (await page.download('xlsx')).getAttribute('aria-busy')).toBe('true');

    await router.navigateByUrl(`${VIEW}/${B}`);
    await settle();
    const buttonB = await page.download('xlsx');
    expect(await buttonB.getAttribute('aria-busy')).toBeNull();

    pending.resolve(fileOf(A, 'xlsx'));
    await settle();
    expect(saved).toEqual([]);
    expect(await page.notice()).toBeNull();

    await buttonB.click();
    await settle();
    expect(saved).toEqual([`test-report-${B}.xlsx`]);
  });

  it('shows the new report when the report id changes while the first read is pending', async () => {
    const first = deferred<TestReportDetailDto>();
    const getReport = vi.fn<ReportsDataService['getReport']>((_p, id) =>
      id === A ? first.promise : Promise.resolve(detailOf(id, 'New B')),
    );
    const { router, settle } = await mountView({ getReport });
    await router.navigateByUrl(`${VIEW}/${A}`);
    await router.navigateByUrl(`${VIEW}/${B}`);
    first.resolve(detailOf(A, 'Old A'));
    await settle();
    const page = await TestbedHarnessEnvironment.loader(router.fixture).getHarness(ViewHarness);
    expect(await (await page.body())!.text()).toContain('New B');
    expect(await (await page.body())!.text()).not.toContain('Old A');
  });

  it('does not save a download started before leaving and returning to the report', async () => {
    const pending = deferred<ReportFile>();
    let requestSignal: AbortSignal | undefined;
    const downloadReport = vi.fn<ReportsDataService['downloadReport']>((_p, _id, _f, signal) => {
      requestSignal = signal;
      return pending.promise;
    });
    const { router, settle, open } = await mountView({ downloadReport });
    const page = await open(A);
    await (await page.download('xlsx')).click();

    await router.navigateByUrl(`${VIEW}/${B}`);
    await settle();
    await router.navigateByUrl(`${VIEW}/${A}`);
    await settle();
    expect(requestSignal?.aborted).toBe(true);

    pending.resolve(fileOf(A, 'xlsx'));
    await settle();
    expect(saved).toEqual([]);
  });

  it('ends the PDF wait and its explanation when the report changes', async () => {
    const downloadReport = vi
      .fn<ReportsDataService['downloadReport']>()
      .mockRejectedValueOnce(
        refused({ kind: 'rate_limited', status: 429, retryable: true, retryAfterSeconds: 60 }),
      );
    const { router, settle, open } = await mountView({ downloadReport });
    const page = await open(A);
    await (await page.download('pdf')).click();
    await settle();
    expect(await (await page.download('pdf')).getAttribute('aria-disabled')).toBe('true');
    expect(await page.notice()).not.toBeNull();

    await router.navigateByUrl(`${VIEW}/${B}`);
    await settle();
    expect(await (await page.download('pdf')).getAttribute('aria-disabled')).toBeNull();
    expect(await page.notice()).toBeNull();
  });

  it('shows the unreadable notice for a snapshot that repeats a section id', async () => {
    const broken = detailOf(A);
    repeatFirstSection(broken.payload);
    const { open } = await mountView({
      getReport: vi.fn<ReportsDataService['getReport']>().mockResolvedValue(broken),
    });
    const page = await open(A);
    expect(await page.unreadable()).not.toBeNull();
    expect(await page.body()).toBeNull();
  });
});
