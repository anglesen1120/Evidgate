import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Meta } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { SharedTestReportDto } from '@evidgate/sdk';
import { vi } from 'vitest';
import {
  RELEASE_SECTION_IDS,
  REPORT_FEATURE_NODE_IDS,
  REPORT_SECTION_IDS,
} from '../../core/dev-fixtures/fixture-report-payload';
import { REPORT_RELEASE_IDS } from '../../core/dev-fixtures/fixture-report-release-payload';
import { buildPublishedReport, reportId } from '../../core/dev-fixtures/fixture-report-seed';
import { ReportsDataService } from '../../core/data/reports-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../core/http/api-error';
import {
  HOSTILE_CASE,
  HOSTILE_KEY,
  HOSTILE_LABEL,
  HOSTILE_REQUIREMENT,
  releasePayload,
} from '../../shared/ui/report-document/report-document.release.testing';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { SharedReportPage } from './shared-report.page';

provideLayoutTestStubs();

function sharedReport(change: Partial<SharedTestReportDto> = {}): SharedTestReportDto {
  const built = buildPublishedReport({
    reportId: reportId(2),
    jobId: 'job-1',
    scopeKind: 'feature_nodes',
    language: 'en',
    selectedIds: REPORT_FEATURE_NODE_IDS.slice(0, 2),
    sections: REPORT_SECTION_IDS,
    createdAt: '2026-11-20T08:00:00Z',
  });
  return {
    scope_kind: built.scope_kind,
    language: built.language,
    created_at: built.created_at,
    expires_at: '2026-12-20T08:00:00Z',
    schema_version: built.schema_version,
    sections: built.sections,
    payload: built.payload,
    ...change,
  };
}

function failure(kind: ApiErrorKind, status: number): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Server says ' + kind,
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
  });
}

describe('SharedReportPage', () => {
  const readShared = vi.fn<ReportsDataService['readShared']>();
  let harness: RouterTestingHarness;
  let page: HTMLElement;

  async function settle(): Promise<void> {
    for (let turn = 0; turn < 3; turn++) {
      await harness.fixture.whenStable();
      await new Promise((done) => setTimeout(done));
      harness.detectChanges();
    }
  }

  async function open(url: string): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([{ path: 'shared/report', component: SharedReportPage }]),
        { provide: ReportsDataService, useValue: { readShared } },
      ],
    });
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, SharedReportPage);
    await settle();
    page = harness.routeNativeElement as HTMLElement;
  }

  const main = (): string => page.querySelector('main')?.textContent?.replace(/\s+/g, ' ') ?? '';
  const metaContent = (name: string): string | null =>
    TestBed.inject(Meta).getTag(`name="${name}"`)?.content ?? null;

  beforeEach(() => {
    readShared.mockReset().mockResolvedValue(sharedReport());
  });

  it('Open_LiveLink_ShowsTheReportWithNoWayIntoTheProduct', async () => {
    await open('/shared/report#abc_123');

    expect(readShared).toHaveBeenCalledWith('abc_123', expect.anything());
    expect(page.querySelector('[data-report-body]')).not.toBeNull();
    expect(page.querySelector('[data-shared-expires]')?.textContent).toContain('2026');
    expect(page.querySelectorAll('a[href]')).toHaveLength(0);
    expect(page.querySelector('[id^="report-download-"]')).toBeNull();
  });

  it('Open_Scope_NamesEachEntryByTitleAndAddsNothingBeyondThePayload', async () => {
    const shared = sharedReport();
    const sections = shared.payload['sections'] as {
      id: string;
      data: { scope: { selected: { id: string; title: string }[] } };
    }[];
    const plan = sections.find((section) => section.id === 'test_plan')!.data;

    await open('/shared/report#abc_123');

    const section = page.querySelector('[data-report-section="test_plan"]');
    const table = section?.querySelector('app-report-document-table');
    const cells = [...(table?.querySelectorAll('tbody td bdi') ?? [])].map((cell) =>
      cell.textContent?.trim(),
    );
    expect(cells).toEqual(plan.scope.selected.map((entry) => entry.title));
    expect(table?.querySelectorAll('app-copy-value-button')).toHaveLength(cells.length);
    for (const entry of plan.scope.selected) {
      expect(table?.textContent).not.toContain(entry.id);
    }
  });

  it('Open_ManualRunReport_NamesTheScopeInsteadOfTheRawKind', async () => {
    readShared.mockResolvedValue(sharedReport({ scope_kind: 'manual_run' }));

    await open('/shared/report#abc_123');

    const scope = page.querySelectorAll('dl > div')[1]?.textContent ?? '';
    expect(scope).toContain('Manual run');
    expect(main()).not.toContain('manual_run');
  });

  it('Open_ReleaseReport_NamesTheScopeAndShowsItsResultsAndTheirLimit', async () => {
    const built = buildPublishedReport({
      reportId: reportId(3),
      jobId: 'job-2',
      scopeKind: 'release',
      language: 'en',
      selectedIds: REPORT_RELEASE_IDS.slice(0, 1),
      sections: RELEASE_SECTION_IDS,
      createdAt: '2026-11-20T08:00:00Z',
    });
    const { scope_kind, sections, payload } = built;
    readShared.mockResolvedValue(sharedReport({ scope_kind, sections, payload }));

    await open('/shared/report#abc_123');

    expect(main()).toContain('Release');
    expect(page.querySelector('[data-report-section="automated_results"]')).not.toBeNull();
    expect(main()).toContain('this is not full requirement coverage');
  });

  it('Open_ReleaseReport_KeepsHostileComponentAndCaseNamesAsInertText', async () => {
    readShared.mockResolvedValue(
      sharedReport({ scope_kind: 'release', payload: releasePayload() }),
    );

    await open('/shared/report#abc_123');

    const text = main();
    for (const value of [HOSTILE_KEY, HOSTILE_LABEL, HOSTILE_CASE, HOSTILE_REQUIREMENT]) {
      expect(text).toContain(value);
    }
    expect(page.querySelectorAll('script, img, b, a[href^="http"]')).toHaveLength(0);
  });

  it('Open_AnyLink_KeepsThePageOutOfSearchAndReferrersWhileShown', async () => {
    await open('/shared/report#abc_123');

    expect(metaContent('robots')).toBe('noindex');
    expect(metaContent('referrer')).toBe('no-referrer');

    harness.fixture.destroy();

    expect(metaContent('robots')).toBeNull();
    expect(metaContent('referrer')).toBeNull();
  });

  it('Theme_Toggled_SwapsTheIconLikeTheAppShell', async () => {
    await open('/shared/report#abc_123');
    const toggle = page.querySelector<HTMLButtonElement>('button[data-shared-theme]');
    const before = { icon: toggle?.innerHTML, pressed: toggle?.getAttribute('aria-pressed') };

    toggle?.click();
    await settle();

    expect(toggle?.getAttribute('aria-pressed')).not.toBe(before.pressed);
    expect(toggle?.innerHTML).not.toBe(before.icon);
    expect(toggle?.classList).toContain('aria-pressed:bg-secondary');
    toggle?.click();
  });

  it.each([
    ['a refused token', '/shared/report#abc_123', 1],
    ['no token', '/shared/report', 0],
    ['a token no header can carry', '/shared/report#%E2%9C%93', 0],
  ])('Open_With_%s_ShowsTheSameUnavailableState', async (_name, url, requests) => {
    readShared.mockRejectedValue(failure('not_found', 404));

    await open(url);

    expect(main()).toContain('This report is not available');
    expect(main()).toContain('The link may be wrong, expired or revoked.');
    expect(main()).not.toContain('Server says');
    expect(page.querySelector('button[data-shared-theme]')).not.toBeNull();
    expect(page.querySelectorAll('main button, a[href]')).toHaveLength(0);
    expect(readShared).toHaveBeenCalledTimes(requests);
  });

  it('Open_ServiceUnreachable_OffersARetryThatShowsTheReport', async () => {
    readShared.mockRejectedValueOnce(failure('network', 0));
    await open('/shared/report#abc_123');
    expect(main()).not.toContain('This report is not available');

    page.querySelector<HTMLButtonElement>('app-error-pattern button')?.click();
    await settle();

    expect(readShared).toHaveBeenCalledTimes(2);
    expect(page.querySelector('[data-report-body]')).not.toBeNull();
  });

  it('Open_RateLimited_ShowsTheWaitInsteadOfTheReport', async () => {
    readShared.mockRejectedValue(failure('rate_limited', 429));

    await open('/shared/report#abc_123');

    expect(page.querySelector('app-retry-after')).not.toBeNull();
    expect(page.querySelector('[data-report-body]')).toBeNull();
  });

  it('Open_SnapshotThisVersionCannotRead_SaysSo', async () => {
    readShared.mockResolvedValue(sharedReport({ payload: { sections: 'nope' } }));

    await open('/shared/report#abc_123');

    expect(page.querySelector('[data-shared-unreadable]')).not.toBeNull();
    expect(page.querySelector('[data-report-body]')).toBeNull();
  });

  it('Sections_Chosen_MoveFocusAndLeaveTheTokenInTheAddress', async () => {
    await open('/shared/report#abc_123');
    const jump = page.querySelector<HTMLButtonElement>('app-report-document-view nav button');

    jump?.click();
    await settle();

    expect(document.activeElement?.tagName).toBe('H2');
    expect(readShared).toHaveBeenCalledTimes(1);
  });

  it('Open_TextThatLooksLikeMarkup_IsShownAsText', async () => {
    const built = buildPublishedReport({
      reportId: reportId(2),
      jobId: 'job-1',
      scopeKind: 'feature_nodes',
      language: 'en',
      selectedIds: REPORT_FEATURE_NODE_IDS.slice(0, 2),
      sections: REPORT_SECTION_IDS,
      strategy: 'Smoke checkout <b>only</b>',
      environment: '<img src=x onerror="window.__xss=1">',
      createdAt: '2026-11-20T08:00:00Z',
    });
    readShared.mockResolvedValue(sharedReport({ payload: built.payload }));

    await open('/shared/report#abc_123');

    const body = page.querySelector('[data-report-body]');
    expect(body?.textContent).toContain('Smoke checkout <b>only</b>');
    expect(body?.querySelector('b, img')).toBeNull();
  });

  it('Open_TokenAtTheHeaderLimit_IsRead', async () => {
    const token = 'a'.repeat(512);

    await open('/shared/report#' + token);

    expect(readShared).toHaveBeenCalledWith(token, expect.anything());
    expect(page.querySelector('[data-report-body]')).not.toBeNull();
  });

  it('Open_TokenOverTheHeaderLimit_SendsNothing', async () => {
    readShared.mockRejectedValue(failure('not_found', 404));

    await open('/shared/report#' + 'a'.repeat(513));

    expect(readShared).not.toHaveBeenCalled();
    expect(main()).toContain('This report is not available');
  });
});
