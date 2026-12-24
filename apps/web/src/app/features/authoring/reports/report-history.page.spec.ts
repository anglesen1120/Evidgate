import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter, Router } from '@angular/router';
import type { TestReportListResponse, TestReportSummaryDto } from '@evidgate/sdk';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ReportHistoryPage } from './report-history.page';

const BASE = '/orgs/o1/projects/p1/authoring';

class PageHarness extends ComponentHarness {
  static hostSelector = 'app-report-history-page';
  readonly rowLinks = this.locatorForAll('a[data-report-link]');
  readonly viewActions = this.locatorForAll('a[data-report-view]');
  readonly newReport = this.locatorForOptional('a[data-new-report]');
  readonly refresh = this.locatorForOptional('button[data-refresh]');
  readonly previous = this.locatorForOptional('button[data-page="previous"]');
  readonly next = this.locatorForOptional('button[data-page="next"]');
  readonly empty = this.locatorForOptional('app-empty-pattern');
  readonly emptyAction = this.locatorForOptional('app-empty-pattern button');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly notFound = this.locatorForOptional('app-not-found-pattern');
  readonly pageError = this.locatorForOptional('[data-page-error]');
  readonly pageRetry = this.locatorForOptional('[data-page-error] button');
  readonly loadRetry = this.locatorForOptional('app-request-state button');
  readonly notes = this.locatorForAll('app-inline-feedback');
  readonly desktopNotice = this.locatorForOptional('app-desktop-required-notice [role="note"]');
  readonly currentSection = this.locatorFor('nav a[aria-current="page"]');
}

function row(id: string): TestReportSummaryDto {
  return {
    report_id: id,
    job_id: 'job-' + id,
    scope_kind: 'feature_nodes',
    language: 'en',
    content_hash: 'sha256:' + 'a'.repeat(64),
    created_at: '2026-11-01T12:00:00Z',
  };
}

function page(ids: string[], next: string | null = null): TestReportListResponse {
  return { items: ids.map(row), next_cursor: next };
}

function failure(kind: ApiErrorKind, status: number, retryAfterSeconds: number | null = null) {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Server says ' + kind,
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds,
  });
}

interface Options {
  readonly permissions?: readonly string[];
  readonly narrow?: boolean;
}

async function setup(answers: (TestReportListResponse | Error)[], options: Options = {}) {
  const list = vi.fn<ReportsDataService['listReports']>();
  for (const answer of answers) {
    if (answer instanceof Error) list.mockRejectedValueOnce(answer);
    else list.mockResolvedValueOnce(answer);
  }
  const granted = new Set(options.permissions ?? ['authoring:read', 'authoring:write']);
  const ended: (() => void)[] = [];
  const desktop = signal(!options.narrow);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      { provide: ReportsDataService, useValue: { listReports: list } },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.has(code),
          currentOrg: signal({ id: 'o1' }),
          currentProject: signal({ id: 'p1' }),
          onSessionEnd: (callback: () => void) => {
            ended.push(callback);
            return () => undefined;
          },
        },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: { canMutate: desktop, narrow: computed(() => !desktop()) },
      },
    ],
  });
  const fixture = TestBed.createComponent(ReportHistoryPage);
  const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, PageHarness);
  const hrefs = async () =>
    Promise.all((await harness.rowLinks()).map((link) => link.getAttribute('href')));
  const requests = () => list.mock.calls.map(([project, query]) => ({ project, ...query }));
  return { fixture, harness, list, ended, hrefs, requests };
}

const links = (...ids: string[]) => ids.map((id) => `${BASE}/reports/${id}`);

beforeEach(() => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe(): void {}
      unobserve(): void {}
      disconnect(): void {}
    },
  );
});
afterEach(() => vi.unstubAllGlobals());

describe('ReportHistoryPage paging', () => {
  it.each([
    ['manual_run', 'Manual run'],
    ['release', 'Release'],
  ] as const)('names the scope of a %s report', async (scope_kind, words) => {
    const { fixture, hrefs } = await setup([
      { items: [{ ...row('r1'), scope_kind }], next_cursor: null },
    ]);

    expect(await hrefs()).toEqual(links('r1'));
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain(words);
    expect(text).not.toContain(scope_kind);
  });

  it('walks forward and back through the opaque cursors and stops at the end', async () => {
    const { harness, hrefs, requests } = await setup([
      page(['r1', 'r2'], 'c2'),
      page(['r3'], 'c3'),
      page(['r4'], null),
      page(['r3'], 'c3'),
      page(['r1', 'r2'], 'c2'),
    ]);

    expect(await hrefs()).toEqual(links('r1', 'r2'));
    expect(await (await harness.previous())!.getAttribute('aria-disabled')).toBe('true');

    await (await harness.next())!.click();
    expect(await hrefs()).toEqual(links('r3'));
    await (await harness.next())!.focus();
    await (await harness.next())!.click();
    expect(await hrefs()).toEqual(links('r4'));
    expect(await (await harness.next())!.isFocused()).toBe(true);
    expect(await (await harness.next())!.getAttribute('aria-disabled')).toBe('true');
    await (await harness.next())!.click();

    await (await harness.previous())!.click();
    expect(await hrefs()).toEqual(links('r3'));
    await (await harness.previous())!.click();
    expect(await hrefs()).toEqual(links('r1', 'r2'));
    expect(requests()).toEqual([
      { project: 'p1', limit: 20 },
      { project: 'p1', limit: 20, cursor: 'c2' },
      { project: 'p1', limit: 20, cursor: 'c3' },
      { project: 'p1', limit: 20, cursor: 'c2' },
      { project: 'p1', limit: 20 },
    ]);
  });

  it('hides the pager controls when one page holds every report', async () => {
    const { harness, hrefs } = await setup([page(['r1'])]);

    expect(await hrefs()).toEqual(links('r1'));
    expect(await harness.next()).toBeNull();
    expect(await (await harness.viewActions())[0]!.getAttribute('aria-label')).toContain(
      '2026-11-01 12:00:00 UTC',
    );
  });

  it('restarts from the first page when the page size changes', async () => {
    const { fixture, harness, requests } = await setup([
      page(['r1'], 'c2'),
      page(['r2'], 'c3'),
      page(['r1', 'r2']),
    ]);
    await (await harness.next())!.click();

    const pager = fixture.debugElement.query(By.directive(DataTablePagerComponent));
    pager.triggerEventHandler('pageSizeChange', 50);
    await fixture.whenStable();

    expect(requests()[2]).toEqual({ project: 'p1', limit: 50 });
  });

  it('keeps the shown rows when a page fails and retries the same page', async () => {
    const { harness, hrefs, requests } = await setup([
      page(['r1'], 'c2'),
      failure('unavailable', 503),
      page(['r2']),
    ]);

    await (await harness.next())!.click();
    expect(await hrefs()).toEqual(links('r1'));
    expect(await (await harness.pageError())!.text()).toContain('Server says unavailable');

    await (await harness.pageRetry())!.click();
    expect(await hrefs()).toEqual(links('r2'));
    expect(await harness.pageError()).toBeNull();
    expect(requests()[2]).toEqual({ project: 'p1', limit: 20, cursor: 'c2' });
  });

  it('refuses a cursor that was already walked instead of looping', async () => {
    const { harness, hrefs } = await setup([page(['r1'], 'c2'), page(['r2'], 'c2')]);

    await (await harness.next())!.click();

    expect(await hrefs()).toEqual(links('r1'));
    expect(await (await harness.pageError())!.text()).toContain('did not advance');
  });

  it('drops the rows when a later page is forbidden', async () => {
    const { harness, hrefs } = await setup([page(['r1'], 'c2'), failure('forbidden', 403)]);

    await (await harness.next())!.click();

    expect(await harness.forbidden()).not.toBeNull();
    expect(await hrefs()).toEqual([]);
  });

  it('clears the rows when the session ends', async () => {
    const { fixture, ended, hrefs } = await setup([page(['r1'])]);
    expect(await hrefs()).toEqual(links('r1'));

    for (const end of ended) end();
    await fixture.whenStable();

    expect(await hrefs()).toEqual([]);
  });
});

describe('ReportHistoryPage states and actions', () => {
  it('offers a writer the create action on an empty list', async () => {
    const { fixture, harness } = await setup([page([])]);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    expect(await (await harness.empty())!.text()).toContain('No test reports yet');
    expect(await (await harness.newReport())!.getAttribute('href')).toBe(`${BASE}/reports/new`);
    await (await harness.emptyAction())!.click();
    await fixture.whenStable();

    expect(navigate).toHaveBeenCalledWith([
      '/orgs',
      'o1',
      'projects',
      'p1',
      'authoring',
      'reports',
      'new',
    ]);
    expect(await (await harness.currentSection()).text()).toBe('Test reports');
  });

  it('gives a reader the same empty title, one notice and no create action', async () => {
    const { harness } = await setup([page([])], { permissions: ['authoring:read'] });

    expect(await (await harness.empty())!.text()).toContain('No test reports yet');
    expect(await harness.emptyAction()).toBeNull();
    expect(await harness.newReport()).toBeNull();
    expect(await harness.notes()).toHaveLength(1);
    expect(await (await harness.notes())[0]!.text()).toContain('Read only');
    expect(await harness.desktopNotice()).toBeNull();
  });

  it('replaces the create action with the desktop notice on a narrow screen', async () => {
    const { harness } = await setup([page([])], { narrow: true });

    expect(await harness.newReport()).toBeNull();
    expect(await harness.emptyAction()).toBeNull();
    expect(await harness.desktopNotice()).not.toBeNull();
  });

  it('shows the forbidden state and requests nothing without authoring read', async () => {
    const { harness, list } = await setup([], { permissions: [] });

    expect(await harness.forbidden()).not.toBeNull();
    expect(await harness.refresh()).toBeNull();
    expect(await harness.newReport()).toBeNull();
    expect(list).not.toHaveBeenCalled();
  });

  it('hides refresh and new report when the server forbids the list', async () => {
    const { harness } = await setup([failure('forbidden', 403)]);

    expect(await harness.forbidden()).not.toBeNull();
    expect(await harness.refresh()).toBeNull();
    expect(await harness.newReport()).toBeNull();
  });

  it('moves focus to the refusal that replaces the list when Refresh is forbidden', async () => {
    const { fixture, harness } = await setup([page(['r1']), failure('forbidden', 403)]);
    const host = fixture.nativeElement as HTMLElement;
    document.body.append(host);
    const refresh = (await harness.refresh())!;

    await refresh.focus();
    await refresh.click();
    await fixture.whenStable();

    expect(document.activeElement?.tagName).toBe('APP-FORBIDDEN-PATTERN');
    host.remove();
  });

  it('shows the not-found state for a project the server does not know', async () => {
    const { harness } = await setup([failure('not_found', 404)]);

    expect(await harness.notFound()).not.toBeNull();
    expect(await harness.empty()).toBeNull();
  });

  it('offers a retry when the first page fails, then shows the reports', async () => {
    const { harness, hrefs } = await setup([failure('unexpected', 500), page(['r1'])]);
    expect(await harness.empty()).toBeNull();

    await (await harness.loadRetry())!.click();

    expect(await hrefs()).toEqual(links('r1'));
  });

  it('holds the retry until the server wait has passed', async () => {
    const { harness, list } = await setup([failure('rate_limited', 429, 60)]);

    expect(await (await harness.loadRetry())!.getProperty<boolean>('disabled')).toBe(true);
    await (await harness.refresh())!.click();

    expect(list).toHaveBeenCalledTimes(1);
  });
});
