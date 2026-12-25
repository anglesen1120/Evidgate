import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import type { RunSummary } from '@evidgate/sdk';
import { HlmIcon } from '@evidgate/ui/icon';

import { rows } from './run-list-store.fixtures';
import { RunListTableComponent } from './run-list-table.component';

const PARENT = '018f0000-0000-7000-8000-000000000071';

/** A terminal run the server holds no decision for, so no other column can borrow a verdict. */
function run(changes: Partial<RunSummary>): RunSummary {
  const [base] = rows(1) as [RunSummary];
  return { ...base, state: 'complete', decision: null, completeness: null, ...changes };
}

describe('Run list evidence, decision and rerun scope', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      imports: [RunListTableComponent],
      providers: [provideZonelessChangeDetection(), provideRouter([])],
    }),
  );

  let fixture: ComponentFixture<RunListTableComponent>;

  async function render(row: RunSummary): Promise<HTMLElement> {
    fixture = TestBed.createComponent(RunListTableComponent);
    fixture.componentRef.setInput('rows', [row]);
    fixture.componentRef.setInput('projectId', 'project-a');
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  function found(root: Element, selector: string): Element {
    const element = root.querySelector(selector);
    if (!element) throw new Error(`Missing ${selector}`);
    return element;
  }
  const cell = (root: HTMLElement, column: string): Element =>
    found(root, `td.cdk-column-${column}`);

  it.each([
    ['missing', run({ completeness: null }), 'Unavailable', 'neutral'],
    ['unparsed', Object.assign(run({}), { completeness: 'unparsed' }), 'Unavailable', 'neutral'],
    ['expired', Object.assign(run({}), { completeness: 'expired' }), 'Unavailable', 'neutral'],
    ['partial', run({ completeness: 'incomplete' }), 'Incomplete', 'warning'],
  ])('never reads %s evidence as a pass', async (_name, row, word, tone) => {
    const root = await render(row);
    const evidence = cell(root, 'evidence');
    const badge = found(evidence, '[data-tone]');

    expect(badge.getAttribute('aria-label')).toBe(`Completeness: ${word}`);
    expect(badge.getAttribute('data-tone')).toBe(tone);
    expect(evidence.textContent).not.toMatch(/pass/i);
    expect(evidence.querySelector('[class*="success"]')).toBeNull();
    const decision = found(cell(root, 'decision'), '[data-tone]');
    expect(decision.getAttribute('aria-label')).toBe('Decision: Pending');
    expect(decision.getAttribute('data-tone')).not.toBe('success');
    expect(cell(root, 'decision').textContent).not.toMatch(/\bPASS\b/);
    const icons = fixture.debugElement
      .queryAll(By.css('td.cdk-column-evidence, td.cdk-column-decision'))
      .flatMap((column) => column.queryAll(By.directive(HlmIcon)))
      .map((icon) => (icon.componentInstance as HlmIcon).name());
    expect(icons.length).toBeGreaterThan(0);
    expect(icons.filter((name) => /check|success|pass/i.test(name))).toEqual([]);
  });

  it('keeps run state, completeness and decision as separately labelled columns', async () => {
    const root = await render(run({ completeness: 'incomplete', decision: 'FAIL' }));
    const headers = [...root.querySelectorAll('th')].map((th) => th.textContent?.trim());

    expect(headers).toEqual(expect.arrayContaining(['Decision', 'State', 'Evidence']));
    expect(cell(root, 'state').textContent).toContain('Complete');
    expect(cell(root, 'evidence').textContent).toContain('Incomplete');
    expect(cell(root, 'evidence').textContent).not.toContain('FAIL');
    expect(cell(root, 'decision').textContent).toContain('FAIL');
  });

  it.each([
    ['failed_subset', 'Failed subset'],
    ['full', 'Full rerun'],
  ] as const)('names a %s rerun and its parent run', async (scope, word) => {
    const root = await render(run({ rerun_scope: scope, parent_run_id: PARENT }));
    const scopeCell = cell(root, 'scope');
    const parent = found(scopeCell, '[data-run-parent]');

    expect(scopeCell.querySelector('[data-run-rerun-scope]')?.textContent?.trim()).toBe(word);
    expect(scopeCell.textContent).not.toContain('Original run');
    expect(scopeCell.textContent).not.toContain('Derived run');
    // One link per record stays the run itself; the parent is stated, not another tab stop.
    expect(scopeCell.querySelector('a')).toBeNull();
    expect(parent.textContent).toContain(`Parent run ${PARENT}`);
  });

  it('shows an original run without a scope heading or a parent link', async () => {
    const scopeCell = cell(await render(run({})), 'scope');

    expect(scopeCell.textContent?.trim()).toBe('Original run');
    expect(scopeCell.querySelector('[data-run-parent]')).toBeNull();
  });
});
