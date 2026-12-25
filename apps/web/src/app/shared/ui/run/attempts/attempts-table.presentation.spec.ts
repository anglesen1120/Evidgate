import { registerLocaleData } from '@angular/common';
import viLocale from '@angular/common/locales/vi';
import { LOCALE_ID, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideLayoutTestStubs } from '../../../testing/layout.testing';
import { DataTableComponent } from '../../data-table/data-table.component';
import { AttemptsTableComponent } from './attempts-table.component';
import { inspect, render, row } from './attempts-table.test-support';

describe('Attempts table shared presentation', () => {
  provideLayoutTestStubs();
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [AttemptsTableComponent],
      providers: [provideZonelessChangeDetection()],
    });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.unstubAllGlobals();
  });

  it('budgets execution identity separately from numeric utility columns', async () => {
    const { root } = await render([row()]);
    expect(root.querySelector('table')?.classList.contains('eg-table-layout')).toBe(true);
    expect(root.querySelector('table')?.classList.contains('table-fixed')).toBe(false);
    const headers = [...root.querySelectorAll('thead th')];
    expect(headers.map((header) => header.getAttribute('data-column-role'))).toEqual([
      'identity',
      'text',
      'status',
      'number',
      'number',
      'actions',
    ]);
    expect(headers[0]?.getAttribute('data-column-priority')).toBe('primary');
    expect(headers[0]?.getAttribute('data-column-kind')).toBe('identifier');
    const numericCells = root.querySelectorAll<HTMLElement>(
      ':is(th,td)[data-column-role="number"]',
    );
    expect(numericCells).toHaveLength(4);
    for (const cell of numericCells) {
      expect(cell.style.minInlineSize).toBe('calc(12ch + var(--eg-space-4) * 2)');
    }
    expect(root.querySelector('h2')?.getAttribute('data-title-size')).toBe('section');
  });

  it('budgets the short normalized status in the fitted shared table', async () => {
    const { fixture, root } = await render([row()]);
    expect(
      fixture.debugElement
        .query(By.directive(DataTableComponent))
        .injector.get(DataTableComponent)
        .fitToContainer(),
    ).toBe(true);
    const statuses = root.querySelectorAll<HTMLElement>(
      'th[data-column-role="status"], td[data-column-role="status"]',
    );
    expect(statuses).toHaveLength(2);
    for (const cell of statuses) {
      expect(cell.style.getPropertyValue('min-inline-size')).toBe(
        'calc(14ch + var(--eg-space-4) * 2)',
      );
    }
  });

  it.each([
    ['recorded', row({ durationMs: 134, artifactCount: 12 })],
    [
      'unavailable',
      row({ durationMs: null, artifactCount: null, rawStatus: 'unknown-'.repeat(20) }),
    ],
  ] as const)(
    'releases every stacked field width and height for %s values',
    async (_name, attempt) => {
      const { fixture, root } = await render([attempt]);
      fixture.debugElement
        .query(By.directive(DataTableComponent))
        .injector.get(DataTableComponent)
        .narrow.set(true);
      await fixture.whenStable();
      const record = root.querySelector('.eg-table-record')!;
      expect(record.querySelectorAll('dt')).toHaveLength(6);
      expect(record.querySelectorAll('dd')).toHaveLength(6);
      expect(record.querySelector('[data-attempt-raw] bdi')?.textContent).toBe(attempt.rawStatus);
      expect(record.querySelector('[data-attempt-duration]')?.textContent?.trim()).toBe(
        attempt.durationMs === null ? 'Not provided' : '134 ms',
      );
      expect(record.querySelector('[data-attempt-artifacts]')?.textContent?.trim()).toBe(
        attempt.artifactCount === null ? 'Not provided' : '12',
      );
      expect(root.querySelector('table')).toBeNull();
    },
  );

  it('localizes fractional durations and grouped artifact counts in Vietnamese', async () => {
    registerLocaleData(viLocale);
    TestBed.overrideProvider(LOCALE_ID, { useValue: 'vi' });
    const { root } = await render([row({ durationMs: 1250, artifactCount: 1234 })]);
    expect(
      root.querySelector('[data-attempt-duration] [data-attempt-value]')?.textContent?.trim(),
    ).toBe('1,25 s');
    expect(
      root.querySelector('[data-attempt-artifacts] [data-attempt-value]')?.textContent?.trim(),
    ).toBe('1.234');
  });

  it('escapes execution and candidate format characters and refuses clipboard copying', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    const executionKey = 'exec\u202e<script>';
    const candidateHash = 'sha256:hash\u202e<script>';
    const { root, fixture } = await render([
      row({
        executionKey,
        healingCandidate: { candidateHash, mode: 'shadow' },
      }),
    ]);
    const identity = root.querySelector('[data-attempt-identity]');
    expect(identity?.classList.contains('grid')).toBe(true);
    expect(identity?.classList.contains('justify-items-start')).toBe(true);
    expect(identity?.classList.contains('gap-(--eg-space-2)')).toBe(true);
    expect(identity?.querySelector('bdi')?.textContent).toBe('exec⟨U+202E⟩<script>');
    const value = identity?.querySelector('bdi');
    const copy = identity?.querySelector('app-copy-value-button');
    expect(copy?.parentElement).toBe(value?.parentElement);
    expect(value?.parentElement?.classList.contains('flex')).toBe(true);
    expect(value?.parentElement?.classList.contains('min-w-0')).toBe(true);
    expect(copy?.classList.contains('shrink-0')).toBe(true);
    identity?.querySelector<HTMLButtonElement>('app-copy-value-button button')?.click();
    await fixture.whenStable();
    expect(writeText).not.toHaveBeenCalled();
    expect(copy?.querySelector('button')?.textContent?.trim()).toBe('Copy failed');
    expect(copy?.querySelector('[role="status"]')?.textContent).toBe(
      'Could not copy Execution. Show the full value and copy it manually.',
    );
    const dialog = await inspect(fixture);
    const candidate = dialog.querySelector('[data-healing-candidate]');
    expect(candidate?.querySelector('bdi')?.textContent).toBe('sha256:hash⟨U+202E⟩<script>');
    candidate?.querySelector<HTMLButtonElement>('app-copy-value-button button')?.click();
    await fixture.whenStable();
    expect(writeText).not.toHaveBeenCalled();
    expect(candidate?.querySelector('button')?.textContent?.trim()).toBe('Copy failed');
    expect(candidate?.querySelector('app-copy-value-button [role="status"]')?.textContent).toBe(
      'Could not copy Healing candidate. Show the full value and copy it manually.',
    );
    expect(root.querySelector('script')).toBeNull();
    expect(root.textContent).not.toContain('\u202e');
  });

  it('copies ordinary execution and candidate identifiers exactly and announces success', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    const executionKey = 'execution-ordinary';
    const candidateHash = `sha256:${'a'.repeat(64)}`;
    const { root, fixture } = await render([
      row({ executionKey, healingCandidate: { candidateHash, mode: 'shadow' } }),
    ]);
    const identity = root.querySelector('[data-attempt-identity]');
    identity?.querySelector<HTMLButtonElement>('app-copy-value-button button')?.click();
    await fixture.whenStable();
    expect(writeText).toHaveBeenCalledTimes(1);
    expect(writeText).toHaveBeenLastCalledWith(executionKey);
    expect(identity?.querySelector('app-copy-value-button [role="status"]')?.textContent).toBe(
      'Execution copied.',
    );
    const dialog = await inspect(fixture);
    const candidate = dialog.querySelector('[data-healing-candidate]');
    candidate?.querySelector<HTMLButtonElement>('app-copy-value-button button')?.click();
    await fixture.whenStable();
    expect(writeText).toHaveBeenCalledTimes(2);
    expect(writeText).toHaveBeenLastCalledWith(candidateHash);
    expect(candidate?.querySelector('app-copy-value-button [role="status"]')?.textContent).toBe(
      'Healing candidate copied.',
    );
  });

  it('keeps the full safe identifier available when clipboard permission is denied', async () => {
    vi.stubGlobal('navigator', {
      clipboard: {
        writeText: vi.fn().mockRejectedValue(new Error('denied')),
      },
    });
    const executionKey = 'execution-'.repeat(80);
    const { root, fixture } = await render([row({ executionKey })]);
    root
      .querySelector<HTMLButtonElement>('[data-attempt-identity] app-copy-value-button button')
      ?.click();
    await fixture.whenStable();
    expect(root.querySelector('[data-attempt-identity] bdi')?.textContent).toBe(executionKey);
    expect(root.querySelector('app-copy-value-button [role="status"]')?.textContent).toContain(
      'Could not copy Execution.',
    );
  });

  it('shows a short attempt id, names whose it is and copies or inspects the full value', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    const attemptId = '018f0000-0000-7000-8000-000000000123';
    const { root, fixture } = await render([row({ attemptId, attemptNo: 2 })]);
    const line = root.querySelector('[data-attempt-identity] [data-attempt-id]');
    expect(line?.querySelector('bdi')?.textContent?.trim()).toBe('018f00…000123');
    expect(root.querySelector('[data-attempt-identity]')?.innerHTML).not.toContain(attemptId);
    const copy = line?.querySelector<HTMLButtonElement>('app-copy-value-button button');
    expect(copy?.getAttribute('aria-label')).toBe('Copy ID of attempt 2 of checkout');
    copy?.click();
    await fixture.whenStable();
    expect(writeText).toHaveBeenLastCalledWith(attemptId);
    const dialog = await inspect(fixture);
    expect(dialog.querySelector('[data-attempt-id] dd')?.textContent).toContain(attemptId);
  });

  it('shows no attempt id line, label or placeholder when the row has none', async () => {
    const { root, fixture } = await render([row()]);
    expect(root.querySelector('[data-attempt-id]')).toBeNull();
    const dialog = await inspect(fixture);
    expect(dialog.querySelector('[data-attempt-id]')).toBeNull();
    expect(dialog.textContent).not.toContain('Attempt ID');
  });
});
