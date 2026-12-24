import { TestBed } from '@angular/core/testing';
import type {
  CreateTestReportRequest,
  TestReportDetailDto,
  TestReportSummaryDto,
} from '@evidgate/sdk';
import { ReportsDataService, type ReportFormat } from '../data/reports-data.service';
import { isApiRequestError } from '../http/api-error';
import { rejectionOf, setupFixtureBackend } from './fixture-backend.test-support';
import { RELEASE_BINDINGS } from './fixture-catalog-release-rows';
import { MANUAL_RELEASE_DRAFT, MANUAL_RELEASE_UNKNOWN } from './fixture-manual-run-seed';
import { REPORT_HTML_TITLE } from './fixture-report-payload';
import { requirementId } from './fixture-requirement-seed';

const NODE_A = '018f0000-0000-7000-8000-000000000101';
const REQUIREMENT_1 = requirementId(1);

interface PayloadSection {
  readonly id: string;
  readonly data: Record<string, unknown>;
}

function sectionsOf(detail: TestReportDetailDto): PayloadSection[] {
  const sections = detail.payload['sections'];
  if (!Array.isArray(sections)) throw new Error('detail payload has no sections');
  return sections.map((section) => {
    if (typeof section !== 'object' || section === null) throw new Error('bad section');
    const id: unknown = Reflect.get(section, 'id');
    const data: unknown = Reflect.get(section, 'data');
    if (typeof id !== 'string' || typeof data !== 'object' || data === null) {
      throw new Error('bad section fields');
    }
    return { id, data: Object.fromEntries(Object.entries(data)) };
  });
}

async function apiErrorOf(promise: Promise<unknown>, status?: number) {
  const error = await rejectionOf(promise);
  if (!isApiRequestError(error)) throw new Error('expected an ApiRequestError');
  if (status !== undefined) expect(error.error.status).toBe(status);
  return error.error;
}

const CREATE_BODY: CreateTestReportRequest = {
  scope_kind: 'feature_nodes',
  selected_ids: [NODE_A],
  sections: ['execution', 'test_cases'],
  language: 'en',
  strategy: 'Smoke <b>x</b>',
  environment: 'Chromium',
};

describe('test-report fixture scenario', () => {
  afterEach(() => TestBed.resetTestingModule());

  function setup() {
    const harness = setupFixtureBackend();
    return { ...harness, reports: TestBed.inject(ReportsDataService) };
  }

  async function firstReport(reports: ReportsDataService): Promise<TestReportSummaryDto> {
    const page = await reports.listReports('p1');
    const row = page.items[0];
    if (row === undefined) throw new Error('expected a seeded report');
    return row;
  }

  it('pages published reports newest first, including vi and en seeds', async () => {
    const { reports } = setup();
    const first = await reports.listReports('p1', { limit: 2 });
    const second = await reports.listReports(
      'p1',
      first.next_cursor === null ? { limit: 2 } : { limit: 2, cursor: first.next_cursor },
    );
    expect(first.items).toHaveLength(2);
    const newest = first.items[0]?.created_at ?? '';
    const older = first.items[1]?.created_at ?? '';
    expect(newest >= older).toBe(true);
    expect(second.items).toHaveLength(2);
    expect(second.items[0]?.report_id).not.toBe(first.items[0]?.report_id);
    const all = await reports.listReports('p1');
    expect(all.items).toHaveLength(20);
    expect(all.next_cursor).not.toBeNull();
    const rest = await reports.listReports(
      'p1',
      all.next_cursor === null ? {} : { cursor: all.next_cursor },
    );
    expect(rest.items).toHaveLength(4);
    expect(rest.next_cursor).toBeNull();
    expect(all.items.some((row) => row.language === 'vi')).toBe(true);
    expect(all.items.some((row) => row.language === 'en')).toBe(true);
  });

  it('progresses a job pending, running, complete and publishes its detail', async () => {
    const { reports, handled } = setup();
    const accepted = await reports.createReport('p1', CREATE_BODY, 'intent-progress');
    expect((await reports.createReport('p1', CREATE_BODY, 'intent-progress')).job_id).toBe(
      accepted.job_id,
    );
    expect(handled.filter((request) => request.method === 'POST')).toHaveLength(2);
    expect((await reports.getJob('p1', accepted.job_id)).state).toBe('pending');
    expect((await reports.getJob('p1', accepted.job_id)).state).toBe('running');
    const complete = await reports.getJob('p1', accepted.job_id);
    expect(complete.state).toBe('complete');
    const detail = await reports.getReport('p1', complete.report_id ?? '');
    expect(detail.sections).toEqual(['execution', 'test_cases']);
    expect(detail.language).toBe('en');
    expect(detail.selected_ids).toEqual(CREATE_BODY.selected_ids);
    expect(detail.payload['request']).toEqual({
      strategy: CREATE_BODY.strategy,
      environment: CREATE_BODY.environment,
    });
  });

  it('serves payload sections with the required manual, release, coverage and HTML states', async () => {
    const { reports } = setup();
    const seed = await firstReport(reports);
    const detail = await reports.getReport('p1', seed.report_id);
    const sections = sectionsOf(detail);
    expect(sections.map((section) => section.id)).toEqual(detail.sections);
    const serialized = JSON.stringify(sections);
    expect(serialized).toContain('Checkout <b>x</b> renders as text');
    expect(serialized).toContain(REPORT_HTML_TITLE);
    expect(serialized).toContain('"state":"none"');
    expect(serialized).toContain('"state":"not_applicable"');
    expect(serialized).toContain('"uncovered_requirements":1');
    expect(serialized).toContain('"unlinked_cases":1');
    expect(serialized).toContain('"stale_links":1');
    expect(detail.payload['scope']).toEqual({
      kind: seed.scope_kind,
      selected_ids: detail.selected_ids,
    });
  });

  it('builds a release report and refuses what the server refuses on a release', async () => {
    const { reports } = setup();
    const body: CreateTestReportRequest = {
      scope_kind: 'release',
      selected_ids: [RELEASE_BINDINGS[0].release_id],
      sections: ['automated_results'],
      language: 'en',
    };
    const accepted = await reports.createReport('p1', body, 'intent-release');
    await reports.getJob('p1', accepted.job_id);
    await reports.getJob('p1', accepted.job_id);
    const complete = await reports.getJob('p1', accepted.job_id);
    const detail = await reports.getReport('p1', complete.report_id ?? '');
    expect(sectionsOf(detail).map((section) => section.id)).toEqual(['automated_results']);

    const refusedAt = async (change: Partial<CreateTestReportRequest>, key: string) =>
      (await apiErrorOf(reports.createReport('p1', { ...body, ...change }, key), 422)).details;
    expect(await refusedAt({ selected_ids: [MANUAL_RELEASE_DRAFT] }, 'draft')).toEqual([
      { path: '/selected_ids', reason: 'release_not_active' },
    ]);
    expect(await refusedAt({ selected_ids: [MANUAL_RELEASE_UNKNOWN] }, 'unknown')).toEqual([
      { path: '/selected_ids', reason: 'unknown_selection' },
    ]);
    expect(await refusedAt({ scope_kind: 'feature_nodes', selected_ids: [NODE_A] }, 'n')).toEqual([
      { path: '/sections/0', reason: 'unsupported_section' },
    ]);
  });

  it('fails jobs with report_too_large and build_failed from the create toggle', async () => {
    const { reports, toggles } = setup();
    const body: CreateTestReportRequest = {
      scope_kind: 'requirements',
      selected_ids: [REQUIREMENT_1],
      sections: ['traceability'],
      language: 'vi',
    };
    toggles.setVariant('createTestReport', 'report_too_large');
    const large = await reports.createReport('p1', body, 'intent-large');
    await reports.getJob('p1', large.job_id);
    await reports.getJob('p1', large.job_id);
    const failedLarge = await reports.getJob('p1', large.job_id);
    expect(failedLarge.state).toBe('failed');
    expect(failedLarge.failure_reason).toBe('report_too_large');
    expect(failedLarge.report_id).toBeNull();

    toggles.setVariant('createTestReport', 'build_failed');
    const built = await reports.createReport('p1', body, 'intent-build');
    await reports.getJob('p1', built.job_id);
    await reports.getJob('p1', built.job_id);
    const failedBuild = await reports.getJob('p1', built.job_id);
    expect(failedBuild.state).toBe('failed');
    expect(failedBuild.failure_reason).toBe('build_failed');
  });

  it('forces a failed job outcome through the job toggle and refuses a changed replay', async () => {
    const { reports, toggles } = setup();
    toggles.setVariant('getTestReportJob', 'report_too_large');
    const accepted = await reports.createReport('p1', CREATE_BODY, 'intent-job-variant');
    const failed = await reports.getJob('p1', accepted.job_id);
    expect(failed.state).toBe('failed');
    expect(failed.failure_reason).toBe('report_too_large');
    toggles.setVariant('getTestReportJob', 'ok');
    const changed: CreateTestReportRequest = { ...CREATE_BODY, language: 'vi' };
    const conflict = await apiErrorOf(
      reports.createReport('p1', changed, 'intent-job-variant'),
      409,
    );
    expect(conflict.code).toBe('idempotency_conflict');
  });

  it('downloads bytes with the fixed filename and media type', async () => {
    const { reports, handled } = setup();
    const reportId = (await firstReport(reports)).report_id;
    const cases: readonly [ReportFormat, string][] = [
      ['xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'],
      ['docx', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'],
      ['pdf', 'application/pdf'],
    ];
    for (const [format, media] of cases) {
      const file = await reports.downloadReport('p1', reportId, format);
      expect(file.filename).toBe(`test-report-${reportId}.${format}`);
      expect(file.blob.type).toBe(media);
      expect(file.blob.size).toBeGreaterThan(0);
      expect(await file.blob.text()).toContain(reportId);
    }
    expect(handled.filter((request) => request.method === 'GET').length).toBeGreaterThan(0);
  });

  it('selects refusals, retry hints and unknown selections through variants', async () => {
    const { reports, toggles } = setup();
    const reportId = (await firstReport(reports)).report_id;
    for (const variant of ['forbidden', 'not-found', 'unauthorized'] as const) {
      toggles.setVariant('getTestReport', variant);
      const status = variant === 'forbidden' ? 403 : variant === 'not-found' ? 404 : 401;
      await apiErrorOf(reports.getReport('p1', reportId), status);
    }
    const cases: readonly [string, number, string, () => Promise<unknown>][] = [
      [
        'payload-too-large',
        413,
        'payload_too_large',
        () => reports.createReport('p1', CREATE_BODY, 'intent-413'),
      ],
      [
        'report_pdf_limit_exceeded',
        422,
        'report_pdf_limit_exceeded',
        () => reports.downloadReport('p1', reportId, 'pdf'),
      ],
      ['rate-limited', 429, 'rate_limited', () => reports.downloadReport('p1', reportId, 'xlsx')],
    ];
    for (const [variant, status, code, call] of cases) {
      toggles.setVariant('downloadTestReport', variant);
      toggles.setVariant('createTestReport', variant);
      const error = await apiErrorOf(call(), status);
      expect(error.code).toBe(code);
    }
    toggles.setVariant('downloadTestReport', 'rate-limited');
    const limited = await apiErrorOf(reports.downloadReport('p1', reportId, 'xlsx'), 429);
    expect(limited.retryAfterSeconds).toBe(1);
    toggles.setVariant('createTestReport', 'unknown-selection');
    const unknown = await apiErrorOf(
      reports.createReport('p1', CREATE_BODY, 'intent-unknown'),
      422,
    );
    expect(unknown.details[0]?.reason).toBe('unknown_selection');
    toggles.setVariant('createTestReport', 'ok');
    const invalid = await apiErrorOf(
      reports.createReport(
        'p1',
        { ...CREATE_BODY, selected_ids: ['018f0000-0000-7000-8000-0000000000ff'] },
        'intent-invalid-selection',
      ),
      422,
    );
    expect(invalid.details[0]?.reason).toBe('unknown_selection');
  });
});
