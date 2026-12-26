import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import type { ReportComparison, RunReport, RunStateDto } from '@evidgate/sdk';
import { HlmIcon } from '@evidgate/ui/icon';
import { vi, type Mock } from 'vitest';

import { ArtifactDataService } from '../../../core/data/artifact-data.service';
import { ReportComparisonDataService } from '../../../core/data/report-comparison-data.service';
import { RunsDataService } from '../../../core/data/runs-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { apiError } from '../../../shared/testing/http-data.testing';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { runState } from '../onboarding.store.test-support';
import { OnboardingReportCompareComponent } from './report-compare.component';
import { ReportCompareStore } from './report-compare.store';
import { OPEN_DOWNLOAD } from '../../../shared/browser/signed-url';
import { comparison, fromWire, REPORT } from './report-compare.test-support';

interface World {
  run?: RunStateDto | null;
  reports?: readonly RunReport[];
  comparisons?: (reportId: string, cursor: string | undefined) => Promise<ReportComparison>;
  listReports?: () => Promise<{ items: RunReport[]; next_cursor: string | null }>;
  permissions?: readonly string[];
  openEntries?: readonly string[];
}

/** A report status the client type does not name, the way a newer server could send one. */
function expiredComparison(): ReportComparison {
  const served = comparison({ cases: [] });
  Object.assign(served.summary, { status: 'expired' });
  return served;
}

describe('OnboardingReportCompareComponent', () => {
  let fixture: ComponentFixture<OnboardingReportCompareComponent>;
  let root: HTMLElement;
  let observed: (RunStateDto | null)[];
  let openDownload: Mock<(url: string) => boolean>;
  let data: {
    listReports: Mock;
    getComparison: Mock;
    getDownloadUrl: Mock;
  };

  afterEach(() => vi.unstubAllGlobals());

  const answering = (report: ReportComparison) => () => Promise.resolve(report);

  async function settle(): Promise<void> {
    for (let turn = 0; turn < 5; turn += 1) await fixture.whenStable();
  }

  async function mount(world: World = {}): Promise<void> {
    vi.stubGlobal(
      'ResizeObserver',
      class {
        observe(): void {}
        unobserve(): void {}
        disconnect(): void {}
      },
    );
    const run = world.run === undefined ? runState('run-1', 'evidence-1') : world.run;
    const reports = world.reports ?? [REPORT];
    data = {
      listReports: vi.fn(
        world.listReports ?? (() => Promise.resolve({ items: [...reports], next_cursor: null })),
      ),
      getComparison: vi.fn(
        (_run: string, reportId: string, query: { cursor?: string }) =>
          world.comparisons?.(reportId, query.cursor) ?? Promise.resolve(comparison()),
      ),
      getDownloadUrl: vi.fn(() =>
        Promise.resolve({
          artifact_id: 'art-1',
          download_url: 'https://storage.example.test/art-1',
          expires_at: '2026-12-01T11:00:00Z',
        }),
      ),
    };
    const open = world.openEntries ?? ['runs', 'catalog'];
    openDownload = vi.fn<(url: string) => boolean>(() => true);
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: ReportComparisonDataService, useValue: data },
        { provide: ArtifactDataService, useValue: data },
        { provide: OPEN_DOWNLOAD, useValue: openDownload },
        {
          provide: RunsDataService,
          useValue: {
            get: vi.fn(() => Promise.resolve(run)),
            list: vi.fn(() => Promise.resolve({ items: [], next_cursor: null })),
          },
        },
        {
          provide: SessionStore,
          useValue: {
            has: (code: string) => (world.permissions ?? ['artifact:read']).includes(code),
          },
        },
        { provide: ENTRY_ACTIVE, useValue: (id: string) => open.includes(id) },
      ],
    });
    fixture = TestBed.createComponent(OnboardingReportCompareComponent);
    observed = [];
    fixture.componentInstance.runObserved.subscribe((value) => observed.push(value));
    fixture.componentRef.setInput('orgId', 'org-1');
    fixture.componentRef.setInput('projectId', 'project-1');
    fixture.componentRef.setInput('sampleRun', run);
    root = fixture.nativeElement as HTMLElement;
    await settle();
  }

  const find = (id: string): HTMLElement | null => root.querySelector(`[data-testid="${id}"]`);
  const text = (id: string): string => find(id)?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

  it('says no run exists and reads no report', async () => {
    await mount({ run: null });
    expect(find('onboarding-compare-empty')?.getAttribute('data-state')).toBe('no-run');
    expect(data.listReports).not.toHaveBeenCalled();
  });

  it('waits for a report while the run is not settled', async () => {
    await mount({ run: runState('run-1', null), reports: [] });
    expect(find('onboarding-compare-empty')?.getAttribute('data-state')).toBe('waiting');
    expect(find('onboarding-compare-checking')).not.toBeNull();
  });

  it('says no report so far, keeps the step open and offers to check again', async () => {
    await mount({ reports: [] });
    expect(find('onboarding-compare-empty')?.getAttribute('data-state')).toBe('no-report');
    expect(text('onboarding-compare-empty')).toContain('so far');
    expect(text('onboarding-compare-empty')).toContain('does not block setup');
    expect(find('onboarding-compare-check')).not.toBeNull();
  });

  it('shows the newest report first and reports the run it read', async () => {
    const run = runState('run-1', 'evidence-1');
    await mount({
      run,
      reports: [REPORT, { ...REPORT, report_id: 'rep-0', created_at: '2026-11-01T10:00:00Z' }],
    });
    expect(data.getComparison).toHaveBeenCalledWith('run-1', 'rep-1', { limit: 100 });
    expect(find('onboarding-compare-reports')?.querySelector('hlm-select')).not.toBeNull();
    expect(text('onboarding-compare-verdict')).toContain('Matches the report');
    expect(observed).toEqual([run]);
  });

  it('shows declared beside observed and marks an absent count as not stated', async () => {
    await mount({
      comparisons: answering(comparison({}, { declared_skipped: null, declared_tests: 3 })),
    });
    const skipped = root.querySelector('[data-count="skipped"]')?.textContent;
    expect(skipped).toContain('not stated by the producer');
    expect(root.querySelector('[data-count="tests"]')?.textContent).toMatch(/3\s*2\s*Different/);
    expect(text('onboarding-compare-verdict')).toContain('Not a confirmed match');
  });

  it('states every code with its count and plain reason, and shows an unknown code as its word', async () => {
    const codes = [
      'count_mismatch',
      'status_mismatch',
      'unmapped_case',
      'duplicate_case',
      'identity_dropped',
      'later_code',
    ];
    await mount({
      comparisons: answering(
        fromWire({
          discrepancies: codes,
          discrepancy_counts: codes.map((code, index) => ({ code, count: index + 2 })),
          summary: comparison({}, { status: 'partial' }).summary,
        }),
      ),
    });
    const texts = codes.map(
      (code) => root.querySelector(`[data-code="${code}"]`)?.textContent ?? '',
    );
    texts.forEach((value, index) => expect(value).toContain(`Count: ${index + 2}`));
    expect(texts[0]).toContain('number of tests');
    expect(texts[1]).toContain('failures, errors or skipped');
    expect(texts[2]).toContain('did not plan');
    expect(texts[3]).toContain('same planned execution');
    expect(texts[4]).toContain('cannot be mapped later');
    expect(texts[5]).toContain('later_code');
    expect(texts[5]).toContain('does not know this code');
    expect(text('onboarding-compare-attribution')).toContain('does not store which test case');
  });

  it.each<[string, World]>([
    ['no report yet', { reports: [] }],
    ['a run still waiting', { run: runState('run-1', null), reports: [] }],
    [
      'an unparsed report',
      { comparisons: answering(comparison({ cases: [] }, { status: 'malformed' })) },
    ],
    [
      'an unsupported report',
      { comparisons: answering(comparison({ cases: [] }, { status: 'unsupported' })) },
    ],
    ['a report read in part', { comparisons: answering(comparison({}, { status: 'partial' })) }],
    [
      'a count the producer left out',
      { comparisons: answering(comparison({}, { declared_tests: null })) },
    ],
    ['an expired report', { comparisons: answering(expiredComparison()) }],
    ['matching counts', {}],
  ])('never reads %s as a passing result', async (_name, world) => {
    await mount(world);
    expect(root.textContent).not.toMatch(/\bPASS\b/);
    expect(root.querySelector('[data-tone="success"]')).toBeNull();
    const icons = fixture.debugElement
      .queryAll(By.directive(HlmIcon))
      .map((icon) => (icon.componentInstance as HlmIcon).name());
    expect(icons.length).toBeGreaterThan(0);
    expect(icons.filter((name) => /check|success|pass/i.test(name))).toEqual([]);
  });

  it('gives a refused report its reason and no counts or cases', async () => {
    await mount({
      comparisons: answering(
        comparison(
          { reason: 'dtd_prohibited', discrepancies: ['malformed'], cases: [] },
          { status: 'malformed', declared_tests: null, observed_tests: 0 },
        ),
      ),
    });
    expect(text('onboarding-compare-verdict')).toContain('could not be read');
    expect(text('onboarding-compare-reason')).toContain('DTD');
    expect(find('onboarding-compare-counts')).toBeNull();
    expect(find('onboarding-compare-cases')).toBeNull();
    expect(root.querySelector('[data-code="malformed"]')?.textContent).not.toMatch(/Count/);
  });

  it('shows an unsupported report with the raw word of an unknown reason', async () => {
    await mount({
      comparisons: answering(
        fromWire({
          reason: 'later_reason',
          cases: [],
          summary: comparison({}, { status: 'unsupported' }).summary,
        }),
      ),
    });
    expect(text('onboarding-compare-verdict')).toContain('not supported');
    expect(text('onboarding-compare-reason')).toContain('later_reason');
  });

  it('links to the unmapped list and the run only where those screens are open', async () => {
    const answer = answering(
      comparison({ discrepancies: ['unmapped_case'] }, { status: 'partial' }),
    );
    await mount({ comparisons: answer });
    expect(find('onboarding-compare-mappings')?.getAttribute('href')).toBe(
      '/orgs/org-1/projects/project-1/catalog/mappings',
    );
    expect(find('onboarding-compare-open-run')?.getAttribute('href')).toBe(
      '/orgs/org-1/projects/project-1/runs/run-1',
    );

    TestBed.resetTestingModule();
    await mount({ comparisons: answer, openEntries: [] });
    expect(root.querySelector('[data-code="unmapped_case"]')).not.toBeNull();
    expect(find('onboarding-compare-mappings')).toBeNull();
    expect(find('onboarding-compare-open-run')).toBeNull();
    expect(root.querySelectorAll('a')).toHaveLength(0);
  });

  it('loads further case pages without duplicates and keeps focus at the list', async () => {
    const all = Array.from({ length: 201 }, (_, index) => ({
      case_ref: `case-${String(index).padStart(3, '0')}`,
      declared_status: 'passed',
      observed_events: index === 200 ? 2 : 1,
      discrepancies: [],
    }));
    await mount({
      comparisons: (_id, cursor) => {
        // Each follow-up page repeats the previous row, as a shifted keyset window does.
        const start = cursor === undefined ? 0 : Number(cursor) - 1;
        const end = Math.min(start + (cursor === undefined ? 100 : 101), all.length);
        return Promise.resolve(
          comparison({
            cases: all.slice(start, end),
            next_cursor: end < all.length ? String(end) : null,
          }),
        );
      },
    });
    document.body.append(root);
    for (let page = 0; page < 2; page += 1) {
      const more = find('onboarding-compare-more-cases') as HTMLButtonElement;
      more.focus();
      more.click();
      await settle();
    }
    expect(find('onboarding-compare-more-cases')).toBeNull();
    expect(document.activeElement?.id).toBe('onboarding-compare-cases-title');
    expect(text('onboarding-compare-announcement')).toBe('Test cases shown: 201');
    const table = fixture.debugElement.children
      .flatMap((child) => child.queryAll((node) => node.name === 'app-data-table'))
      .at(0);
    const rows = (table?.componentInstance as { rows: () => { case_ref: string }[] }).rows();
    expect(rows).toHaveLength(201);
    expect(new Set(rows.map((row) => row.case_ref)).size).toBe(201);
    root.remove();
  }, 20_000); // 201 rendered rows run past the default under a loaded runner.

  it('explains the open step only while the run has no evidence', async () => {
    await mount({ run: runState('run-1', null) });
    expect(text('onboarding-compare-awaiting-evidence')).toContain('do not need to do anything');

    TestBed.resetTestingModule();
    await mount();
    expect(find('onboarding-compare-awaiting-evidence')).toBeNull();
  });

  it('keeps focus at the selector and announces when the last older reports arrive', async () => {
    const older = { ...REPORT, report_id: 'rep-0', created_at: '2026-11-01T10:00:00Z' };
    let calls = 0;
    await mount({
      listReports: () =>
        Promise.resolve(
          (calls += 1) === 1
            ? { items: [REPORT], next_cursor: '1' }
            : { items: [older], next_cursor: null },
        ),
    });
    document.body.append(root);
    const more = find('onboarding-compare-more-reports')!;
    more.focus();
    more.click();
    await settle();

    expect(find('onboarding-compare-more-reports')).toBeNull();
    expect(document.activeElement?.id).toBe('onboarding-compare-report');
    expect(text('onboarding-compare-announcement')).toBe(
      'Older reports loaded. Reports in the list: 2',
    );
    root.remove();
  });

  it('does not announce older reports as loaded when their page failed', async () => {
    let calls = 0;
    await mount({
      listReports: () =>
        (calls += 1) === 1
          ? Promise.resolve({ items: [REPORT], next_cursor: '1' })
          : Promise.reject(apiError('unavailable', 503)),
    });
    find('onboarding-compare-more-reports')!.click();
    await settle();

    expect(calls).toBe(2);
    expect(text('onboarding-compare-announcement')).toBe('Matches the report');
  });

  it('announces a later check over the earlier page of cases', async () => {
    await mount({
      comparisons: (_id, cursor) => {
        const row = { declared_status: 'passed', observed_events: 1, discrepancies: [] };
        return Promise.resolve(
          comparison({
            cases: [{ ...row, case_ref: cursor === undefined ? 'case-1' : 'case-2' }],
            next_cursor: cursor === undefined ? '1' : null,
          }),
        );
      },
    });
    find('onboarding-compare-more-cases')!.click();
    await settle();
    expect(text('onboarding-compare-announcement')).toBe('Test cases shown: 2');

    fixture.debugElement.injector.get(ReportCompareStore).checkNow();
    await settle();
    expect(text('onboarding-compare-announcement')).toBe('Checked. Matches the report');
  });

  it('announces a comparison that could not be read', async () => {
    await mount({ comparisons: () => Promise.reject(apiError('unavailable', 503)) });
    expect(text('onboarding-compare-announcement')).toBe(
      'The comparison of this report could not be read.',
    );
  });

  it('renders producer text as text, with bidirectional controls made visible', async () => {
    await mount({
      reports: [{ ...REPORT, producer_kind: '<img src=x onerror=alert(1)>\u202e' }],
      comparisons: answering(
        comparison({
          cases: [
            {
              case_ref: '<b>bold</b>\u202eref',
              declared_status: '<script>x</script>',
              observed_events: 3,
              discrepancies: [],
            },
          ],
        }),
      ),
    });
    const panel = find('onboarding-compare-cases')!;
    expect(panel.querySelector('b, script')).toBeNull();
    expect(panel.textContent).toContain('<b>bold</b>⟨U+202E⟩ref');
    expect(panel.textContent).toContain('<script>x</script>');
    expect(panel.textContent).toContain('Reported more than once');
    expect(find('onboarding-compare-report-facts')?.querySelector('img')).toBeNull();
    expect(text('onboarding-compare-report-facts')).toContain('⟨U+202E⟩');
  });

  it('disables the download with its reason without artifact:read', async () => {
    await mount({ permissions: [] });
    const button = find('onboarding-compare-download')!;
    expect(button.getAttribute('aria-disabled')).toBe('true');
    expect(button.hasAttribute('disabled')).toBe(true);
    expect(text('onboarding-compare-download-reason')).toContain('artifact:read');
    button.click();
    await settle();
    expect(data.getDownloadUrl).not.toHaveBeenCalled();
  });

  it('shows the server reason when the download gate refuses', async () => {
    await mount();
    const refusal: ApiError = {
      ...apiError('forbidden', 403).error,
      code: 'sensitivity_forbidden',
      message: 'this artifact needs a higher sensitivity clearance',
    };
    data.getDownloadUrl.mockRejectedValue(new ApiRequestError(refusal));
    find('onboarding-compare-download')!.click();
    await settle();
    expect(text('onboarding-compare-download-server')).toBe(refusal.message);
    expect(openDownload).not.toHaveBeenCalled();
  });

  it('hands the browser to the storage URL once and says only that it started', async () => {
    await mount();
    const button = find('onboarding-compare-download')!;
    button.click();
    button.click();
    await settle();
    expect(data.getDownloadUrl).toHaveBeenCalledOnce();
    expect(openDownload).toHaveBeenCalledExactlyOnceWith('https://storage.example.test/art-1');
    expect(root.textContent).toContain('Download started.');
    expect(root.textContent).toContain('allow pop-ups');
    expect(root.innerHTML).not.toContain('storage.example.test');
  });

  it.each([
    ['forbidden', 403, 'app-forbidden-pattern'],
    ['not_found', 404, 'app-not-found-pattern'],
    ['rate_limited', 429, 'app-retry-after'],
    ['unavailable', 503, 'app-retry-after'],
    ['network', 0, 'app-error-pattern'],
  ] as const)('shows the %s state for a refused report list', async (kind, status, panel) => {
    await mount({
      listReports: () => Promise.reject(apiError(kind, status)),
    });
    expect(root.querySelector(panel)).not.toBeNull();
    expect(find('onboarding-compare-reports')).toBeNull();
  });

  it('follows the signed URL in a new tab with no opener or referrer and leaves no link behind', () => {
    TestBed.resetTestingModule();
    const follow = TestBed.inject(OPEN_DOWNLOAD);
    const followed: string[][] = [];
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      followed.push([this.href, this.target, this.rel, this.referrerPolicy]);
    });

    follow('https://storage.example.test/signed');

    expect(followed).toEqual([
      ['https://storage.example.test/signed', '_blank', 'noopener noreferrer', 'no-referrer'],
    ]);
    expect(document.querySelector('a[href^="https://storage.example.test"]')).toBeNull();
    click.mockRestore();
  });
});
