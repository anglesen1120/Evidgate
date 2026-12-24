import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ReportFormat } from '@evidgate/sdk';
import {
  REPORT_FILE_TOO_LARGE_FOR_BROWSER,
  ReportsDataService,
} from '../../../core/data/reports-data.service';
import { buildPublishedReport, reportId } from '../../../core/dev-fixtures/fixture-report-seed';
import {
  REPORT_FEATURE_NODE_IDS,
  REPORT_HTML_TITLE,
  REPORT_SECTION_IDS,
  type ReportLanguage,
} from '../../../core/dev-fixtures/fixture-report-payload';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ReportViewPage } from './report-view.page';

provideLayoutTestStubs();

const ID = reportId(2);

class ViewHarness extends ComponentHarness {
  static hostSelector = 'app-report-view-page';
  readonly buttons = this.locatorForAll('button');
  readonly links = this.locatorForAll('a');
  readonly headings = this.locatorForAll('h2');
  readonly body = this.locatorForOptional('[data-report-body]');
  readonly execution = this.locatorForOptional('[data-report-section="execution"]');
  readonly cases = this.locatorForAll('[data-report-case]');
  readonly expand = this.locatorForOptional('[data-report-expand]');
  readonly unreadable = this.locatorForOptional('[data-report-unreadable]');
  readonly back = this.locatorForOptional('[data-report-back]');
  readonly shares = this.locatorForOptional('app-report-share');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly notFound = this.locatorForOptional('app-not-found-pattern');
  readonly errorPattern = this.locatorForOptional('app-error-pattern');
  readonly retryAfter = this.locatorForOptional('app-retry-after');
  readonly live = this.locatorFor('app-live-status');
  readonly nextPage = this.locatorFor('button[aria-label="Next page"]');
  readonly download = (format: ReportFormat) => this.locatorFor(`#report-download-${format}`)();

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async button(name: string) {
    for (const button of await this.buttons()) if ((await button.text()) === name) return button;
    throw new Error(`no button named ${name}`);
  }
}

// The stored snapshot is free JSON; these narrow it so a test can build shapes the fixture lacks.
type Json = Record<string, unknown>;

function objectAt(value: unknown): Json {
  if (typeof value !== 'object' || value === null) throw new Error('expected an object');
  return value as Json;
}

function listAt(value: unknown): Json[] {
  if (!Array.isArray(value)) throw new Error('expected a list');
  return value.map(objectAt);
}

function dataOf(payload: Json, id: string): Json {
  return objectAt(listAt(payload['sections']).find((section) => section['id'] === id)?.['data']);
}

function report(language: ReportLanguage = 'en', change?: (payload: Json) => void) {
  const built = buildPublishedReport({
    reportId: ID,
    jobId: 'job-1',
    scopeKind: 'feature_nodes',
    language,
    selectedIds: REPORT_FEATURE_NODE_IDS.slice(0, 2),
    sections: REPORT_SECTION_IDS,
    createdAt: '2026-11-20T08:00:00Z',
  });
  const payload = objectAt(structuredClone(built.payload));
  change?.(payload);
  return { ...built, payload };
}

function failure(
  kind: ApiError['kind'],
  status: number,
  extra: Partial<ApiError> = {},
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'refused',
    requestId: 'req-1',
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...extra,
  });
}

const fileFor = (format: ReportFormat) => ({
  blob: new Blob([format]),
  filename: `test-report-${ID}.${format}`,
});

describe('ReportViewPage', () => {
  const getReport = vi.fn<ReportsDataService['getReport']>();
  const downloadReport = vi.fn<ReportsDataService['downloadReport']>();
  const listShares = vi.fn<ReportsDataService['listShares']>();
  const saved: string[] = [];
  let granted: string[];

  beforeEach(() => {
    granted = ['authoring:read'];
    saved.length = 0;
    getReport.mockReset().mockResolvedValue(report());
    listShares.mockReset().mockResolvedValue({ items: [], next_cursor: null });
    downloadReport.mockReset().mockImplementation((_p, _r, format) => {
      return Promise.resolve(fileFor(format));
    });
    URL.createObjectURL = vi.fn(() => 'blob:report');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      if (this.download) saved.push(this.download);
    });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([
          { path: 'orgs/:o/projects/:p/authoring/reports/:reportId', component: ReportViewPage },
        ]),
        { provide: ReportsDataService, useValue: { getReport, downloadReport, listShares } },
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'org' }),
            currentProject: signal({ id: 'project' }),
            has: (permission: string) => granted.includes(permission),
            onSessionEnd: () => () => undefined,
          },
        },
      ],
    });
  });
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.resetTestingModule();
  });

  async function open() {
    const router = await RouterTestingHarness.create();
    await router.navigateByUrl(`/orgs/org/projects/project/authoring/reports/${ID}`);
    const loader = TestbedHarnessEnvironment.loader(router.fixture);
    const page = await loader.getHarness(ViewHarness);
    return { page, router };
  }

  it.each([
    ['manual_run', 'Manual run'],
    ['release', 'Release'],
  ] as const)('names the scope of a %s report', async (scope_kind, words) => {
    getReport.mockResolvedValue({ ...report(), scope_kind });
    const { router } = await open();

    const term = Array.from(router.routeNativeElement?.querySelectorAll('dt') ?? []).find(
      (dt) => dt.textContent?.trim() === 'Scope',
    );
    expect(term?.nextElementSibling?.textContent?.trim()).toBe(words);
  });

  it('renders all four sections with anchors, meta and the report language to a reader', async () => {
    const { page } = await open();

    const titles = await Promise.all((await page.headings()).map((heading) => heading.text()));
    expect(titles).toEqual(['Test plan', 'Test cases', 'Traceability matrix', 'Execution']);
    const anchors = await Promise.all(
      (await page.links()).map((link) => link.getAttribute('href')),
    );
    expect(anchors).toContain('#report-section-traceability');
    expect(await (await page.body())!.getAttribute('lang')).toBe('en');
    expect(await page.text()).toContain('Feature nodes');
    expect(await (await page.download('pdf')).getAttribute('aria-disabled')).toBeNull();
  });

  it('keeps the report language on the content of a Vietnamese report', async () => {
    getReport.mockResolvedValue(report('vi'));
    const { page } = await open();

    expect(await (await page.body())!.getAttribute('lang')).toBe('vi');
    expect(await page.text()).toContain('Ma trận truy vết');
  });

  it('states the missing release decision and manual execution without zeros or a pass', async () => {
    const { page } = await open();

    const text = await (await page.execution())!.text();
    expect(text).toContain('no release decision');
    expect(text).toContain('No manual execution recorded');
    expect(text).not.toMatch(/Total cases|PASS|\b0\b/);
  });

  it('shows a recorded decision with its reasons and the recorded manual counts', async () => {
    getReport.mockResolvedValue(
      report('en', (payload) => {
        const execution = dataOf(payload, 'execution');
        execution['release_decision'] = {
          label: 'Release decision',
          state: 'recorded',
          decision: 'BLOCK',
          reasons_label: 'Reasons',
          reasons: ['smoke failed'],
        };
        execution['manual'] = {
          label: 'Manual results',
          state: 'recorded',
          total_cases: 3,
          counts: [{ label: 'Not executed', count: 2 }],
        };
      }),
    );
    const { page } = await open();

    const text = await (await page.execution())!.text();
    expect(text).toContain('BLOCK');
    expect(text).toContain('smoke failed');
    expect(text).toMatch(/Total cases\s*3/);
    expect(text).toMatch(/Not executed\s*2/);
  });

  it('keeps cases closed until asked and renders markup in a title as text', async () => {
    const { page } = await open();
    const closed = await page.cases();
    expect(await closed[0]!.getAttribute('aria-expanded')).toBe('false');
    expect(await page.text()).not.toContain('A shopper pays and sees confirmation.');

    await (await page.expand())!.click();

    expect(await closed[0]!.getAttribute('aria-expanded')).toBe('true');
    expect(await page.text()).toContain('A shopper pays and sees confirmation.');
    expect(await page.text()).toContain(REPORT_HTML_TITLE);
    expect(document.querySelector('[data-report-body] b')).toBeNull();
  });

  it('says None in the report language for an empty table', async () => {
    getReport.mockResolvedValue(
      report('vi', (payload) => {
        dataOf(payload, 'traceability')['unlinked_cases'] = [];
      }),
    );
    const { page } = await open();

    expect(await page.text()).toContain('Không có');
  });

  it('pages a long table and twenty cases at a time, announcing the page', async () => {
    getReport.mockResolvedValue(
      report('en', (payload) => {
        const data = dataOf(payload, 'test_cases');
        const [group] = listAt(data['groups']);
        const [first] = listAt(group?.['cases']);
        const cases = Array.from({ length: 25 }, (_, n) => ({ ...first, code: `LONG-${n + 1}` }));
        data['groups'] = [{ ...group, cases }];
      }),
    );
    const { page } = await open();
    expect(await page.cases()).toHaveLength(20);

    const next = await page.nextPage();
    await next.click();

    expect(await page.cases()).toHaveLength(5);
    expect(await (await page.live()).text()).toContain('Page 2, Test cases');
  });

  it('offers the files but shows no partial document for an unknown snapshot', async () => {
    getReport.mockResolvedValue(
      report('en', (payload) => {
        payload['schema_version'] = 2;
      }),
    );
    const { page } = await open();

    expect(await (await page.unreadable())!.text()).toContain('This report cannot be displayed');
    expect(await page.body()).toBeNull();
    await (await page.download('docx')).click();
    expect(saved).toEqual([`test-report-${ID}.docx`]);
  });

  it('saves each format under the fixed filename', async () => {
    const { page } = await open();

    for (const format of ['xlsx', 'docx', 'pdf'] as const)
      await (await page.download(format)).click();

    expect(saved).toEqual(['xlsx', 'docx', 'pdf'].map((format) => `test-report-${ID}.${format}`));
    expect(await (await page.live()).text()).toContain('Download started');
  });

  it('runs one download at a time and aborts it when the view goes away', async () => {
    downloadReport.mockImplementation(() => new Promise(() => undefined));
    const { page, router } = await open();

    await (await page.download('pdf')).click();
    await (await page.download('xlsx')).click();

    expect(downloadReport).toHaveBeenCalledTimes(1);
    const pdf = await page.download('pdf');
    expect(await pdf.getAttribute('aria-busy')).toBe('true');
    expect(await pdf.text()).toBe('Preparing PDF…');
    expect(await (await page.download('xlsx')).getAttribute('aria-disabled')).toBe('true');

    router.fixture.destroy();
    expect(downloadReport.mock.calls[0]?.[3]?.aborted).toBe(true);
  });

  it.each([
    ['413', failure('payload_too_large', 413), 'Too large for this format.'],
    [
      'unrenderable',
      failure('validation', 422, { code: 'report_unrenderable' }),
      'This report cannot be turned into a file.',
    ],
    [
      'browser cap',
      failure('unexpected', 200, {
        code: REPORT_FILE_TOO_LARGE_FOR_BROWSER,
        message: 'This file is too large to download here.',
      }),
      'This file is too large to download here.',
    ],
    ['403', failure('forbidden', 403), 'You no longer have access'],
    ['404', failure('not_found', 404), 'This report no longer exists'],
    ['network', failure('network', 0), 'Download failed'],
    ['wrong filename', new Error('missing filename'), 'Download failed'],
  ])('explains a refused download (%s) and saves nothing', async (_name, error, message) => {
    downloadReport.mockRejectedValue(error);
    const { page } = await open();

    await (await page.download('xlsx')).click();

    expect(await page.text()).toContain(message);
    expect(saved).toEqual([]);
  });

  it('retries a failed download of the same format', async () => {
    downloadReport.mockRejectedValueOnce(failure('timeout', 0));
    const { page } = await open();
    await (await page.download('docx')).click();

    await (await page.button('Try again')).click();

    expect(saved).toEqual([`test-report-${ID}.docx`]);
    expect(await page.text()).not.toContain('Download failed');
  });

  it('names the exceeded PDF limit and offers the other formats', async () => {
    downloadReport.mockRejectedValueOnce(
      failure('validation', 422, {
        code: 'report_pdf_limit_exceeded',
        details: [{ reason: 'pdf_pages' }],
      }),
    );
    const { page } = await open();
    await (await page.download('pdf')).click();
    expect(await page.text()).toContain('over the PDF page limit');

    await (await page.button('Download DOCX')).click();
    expect(saved).toEqual([`test-report-${ID}.docx`]);
  });

  it('guards only PDF while the server asks to wait', async () => {
    downloadReport.mockRejectedValueOnce(failure('rate_limited', 429, { retryAfterSeconds: 60 }));
    const { page } = await open();
    await (await page.download('pdf')).click();

    expect(await page.text()).toContain('Another PDF is being prepared.');
    expect(await (await page.download('pdf')).getAttribute('aria-disabled')).toBe('true');
    await (await page.download('pdf')).click();
    expect(downloadReport).toHaveBeenCalledTimes(1);

    await (await page.download('xlsx')).click();
    expect(saved).toEqual([`test-report-${ID}.xlsx`]);
    expect(await page.text()).toContain('Another PDF is being prepared.');
  });

  it('shows the wait panel for an unavailable service and keeps the report', async () => {
    downloadReport.mockRejectedValueOnce(failure('unavailable', 503, { retryAfterSeconds: 30 }));
    const { page } = await open();
    await (await page.download('xlsx')).click();

    expect(await page.retryAfter()).not.toBeNull();
    expect(await page.body()).not.toBeNull();
  });

  it('leaves an expired session to the relay', async () => {
    downloadReport.mockRejectedValueOnce(failure('unauthenticated', 401));
    const { page } = await open();
    await (await page.download('xlsx')).click();

    expect(await page.text()).not.toContain('Download failed');
    expect(await (await page.download('xlsx')).getAttribute('aria-disabled')).toBeNull();
  });

  it('shows not found with a way back to the list', async () => {
    getReport.mockRejectedValue(failure('not_found', 404));
    const { page } = await open();

    expect(await page.notFound()).not.toBeNull();
    expect(await (await page.back())!.getAttribute('href')).toBe(
      '/orgs/org/projects/project/authoring/reports',
    );
    expect(await page.buttons()).toHaveLength(0);
  });

  it('shows forbidden, with no download, when the server refuses the read', async () => {
    getReport.mockRejectedValue(failure('forbidden', 403));
    const { page } = await open();

    expect(await page.forbidden()).not.toBeNull();
    expect(await page.buttons()).toHaveLength(0);
  });

  it('shows forbidden without a request when the caller cannot read authoring', async () => {
    granted = [];
    const { page } = await open();

    expect(await page.forbidden()).not.toBeNull();
    expect(getReport).not.toHaveBeenCalled();
  });

  it('offers a retry after a failed read', async () => {
    getReport.mockRejectedValueOnce(failure('network', 0, { retryable: true }));
    const { page } = await open();
    expect(await page.errorPattern()).not.toBeNull();

    await (await page.button('Retry')).click();

    expect(await page.body()).not.toBeNull();
  });

  it('gives a reader without project write the downloads but no share control or request', async () => {
    const { page } = await open();

    expect(await page.shares()).toBeNull();
    expect(listShares).not.toHaveBeenCalled();
    expect(await (await page.download('pdf')).getAttribute('aria-disabled')).toBeNull();
  });

  it('lists the share links of the shown report for a project writer', async () => {
    granted = ['authoring:read', 'project:write'];
    const { page } = await open();

    expect(await page.shares()).not.toBeNull();
    expect(listShares).toHaveBeenCalledWith('project', ID, { limit: 20 }, expect.anything());
  });
});
