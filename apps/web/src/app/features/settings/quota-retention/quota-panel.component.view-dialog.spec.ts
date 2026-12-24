import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { UsageSummaryDto, UsageSummaryMetricDto, UsageSummaryProjectDto } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { QuotaPanelComponent } from './quota-panel.component';
import { QuotaStore, type QuotaLoadState } from './quota.store';

function project(id: string, used: number, limit: number): UsageSummaryProjectDto {
  return {
    project_id: id,
    scope: 'project',
    used,
    limit,
    warned_at: null,
    blocked_at: null,
    retry_after_seconds: null,
  };
}

function metric(projects: UsageSummaryProjectDto[]): UsageSummaryMetricDto {
  return {
    metric: 'egress_gb',
    scope: 'tenant',
    used: null,
    limit: null,
    warned_at: null,
    blocked_at: null,
    retry_after_seconds: null,
    unavailable_reason: null,
    projects,
    projects_status: { blocked_count: 0, warned_count: 0 },
  };
}

function summary(projects: UsageSummaryProjectDto[]): UsageSummaryDto {
  return { period: '2026-11', project: null, metrics: [metric(projects)], next_cursor: null };
}

function stored(): string {
  return Array.from({ length: localStorage.length }, (_, index) => localStorage.key(index))
    .map((key) => `${key}=${localStorage.getItem(key ?? '')}`)
    .join(' ');
}

describe('Quota panel View dialog across reloads', () => {
  provideLayoutTestStubs();
  const orgId = signal<string | null>('org1');
  const usageSummary = signal<UsageSummaryDto | null>(summary([]));
  const loadState = signal<QuotaLoadState>('ready');
  const projectPaging = signal(false);
  const projectPage = signal(1);
  const projectPageSize = signal(20);
  const projectPagingError = signal(false);
  const reload = vi.fn();
  const load = vi.fn();
  const nextProjectPage = vi.fn();
  const previousProjectPage = vi.fn();
  const setProjectPageSize = vi.fn();
  const retryProjectPage = vi.fn();
  let fixture: ComponentFixture<QuotaPanelComponent>;
  let root: HTMLElement;

  beforeEach(() => {
    orgId.set('org1');
    loadState.set('ready');
    projectPaging.set(false);
    projectPage.set(1);
    projectPageSize.set(20);
    projectPagingError.set(false);
    usageSummary.set(summary([project('project-one', 7, 100), project('project-two', 0, 100)]));
    vi.clearAllMocks();
    TestBed.configureTestingModule({
      imports: [QuotaPanelComponent],
      providers: [
        provideZonelessChangeDetection(),
        {
          provide: QuotaStore,
          useValue: {
            orgId,
            usageSummary,
            loadState,
            load,
            reload,
            projectPage,
            projectPageSize,
            projectPaging,
            projectPagingError,
            hasNextProjectPage: () => usageSummary()?.next_cursor != null,
            nextProjectPage,
            previousProjectPage,
            setProjectPageSize,
            retryProjectPage,
            readError: signal(null),
          },
        },
      ],
    });
    fixture = TestBed.createComponent(QuotaPanelComponent);
    root = fixture.nativeElement as HTMLElement;
  });

  afterEach(() => {
    fixture?.destroy();
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function settle(): Promise<void> {
    fixture.detectChanges();
    await fixture.whenStable();
  }

  const button = (id: string) =>
    root.querySelector<HTMLButtonElement>(`[data-view-record="quota"][data-record-id="${id}"]`);

  async function open(id: string): Promise<HTMLElement> {
    const trigger = button(id);
    if (!trigger) throw new Error('Missing quota View button');
    trigger.focus();
    trigger.click();
    await settle();
    return vi.waitFor(() => {
      const dialog = document.querySelector<HTMLElement>('[data-quota-dialog]');
      if (!dialog) throw new Error('Missing quota dialog');
      return dialog;
    });
  }

  async function escape(): Promise<void> {
    document
      .querySelector('[role="dialog"]')
      ?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
    await settle();
  }

  it('keeps the selected counter by id across ordering, refresh and unsettled reloads, then says it is gone', async () => {
    await settle();
    const dialog = await open('project:egress_gb:project-one');
    expect(dialog.textContent).toContain('project-one');
    expect(dialog.querySelector('[data-quota-detail-used]')?.textContent?.trim()).toBe('7');
    usageSummary.set(summary([project('project-one', 55, 100), project('project-two', 0, 100)]));
    await settle();
    expect(document.body.contains(dialog)).toBe(true);
    expect(dialog.textContent).toContain('project-one');
    expect(dialog.querySelector('[data-quota-detail-used]')?.textContent?.trim()).toBe('55');
    loadState.set('loading');
    usageSummary.set(null);
    await settle();
    expect(document.body.contains(dialog)).toBe(true);
    expect(dialog.textContent).toContain('project-one');
    expect(dialog.querySelector('[data-quota-detail-used]')?.textContent?.trim()).toBe('55');
    loadState.set('ready');
    usageSummary.set(summary([project('project-two', 0, 100)]));
    await settle();
    expect(document.body.contains(dialog)).toBe(true);
    expect(dialog.textContent).toContain('Record no longer available');
    expect(dialog.textContent).toContain('This record is no longer in the list.');
    expect(dialog.textContent).not.toContain('project-one');
    usageSummary.set(summary([project('project-two', 0, 100), project('project-one', 55, 100)]));
    await settle();
    expect(dialog.textContent).toContain('project-one');
    expect(dialog.querySelector('[data-quota-detail-used]')?.textContent?.trim()).toBe('55');
  });

  it('returns focus to the row View button when the dialog closes after a refresh', async () => {
    await settle();
    await open('project:egress_gb:project-one');
    usageSummary.set(summary([project('project-two', 0, 100), project('project-one', 55, 100)]));
    await settle();
    const current = button('project:egress_gb:project-one');
    expect(current).not.toBeNull();
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(current));
  });

  it('returns focus to the list heading when the counter is gone and the dialog closes', async () => {
    await settle();
    await open('project:egress_gb:project-one');
    usageSummary.set(summary([project('project-two', 0, 100)]));
    await settle();
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(root.querySelector('#quota-title')));
  });

  it('never shows a counter of another organization after scope changes', async () => {
    const logged = [
      vi.spyOn(console, 'log'),
      vi.spyOn(console, 'warn'),
      vi.spyOn(console, 'error'),
    ];
    await settle();
    await open('project:egress_gb:project-one');
    orgId.set('org2');
    usageSummary.set(summary([project('project-one', 999, 100)]));
    await settle();
    const dialog = document.querySelector<HTMLElement>('[data-quota-dialog]');
    expect(dialog).not.toBeNull();
    expect(dialog?.textContent).toContain('Record no longer available');
    expect(dialog?.textContent).not.toContain('project-one');
    expect(dialog?.textContent).not.toContain('999');
    expect(stored()).not.toContain('999');
    expect(logged.map((spy) => JSON.stringify(spy.mock.calls)).join(' ')).not.toContain('999');
    await escape();
    await vi.waitFor(() => expect(document.activeElement).toBe(root.querySelector('#quota-title')));
  });
});
