import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { MembershipView, RoleView } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { MemberListComponent } from './member-list.component';
import { RoleMatrixComponent } from './role-matrix.component';

const ROLES: RoleView[] = ['CI producer', 'Test maintainer'].map((name, index) => ({
  id: `role-${index}`,
  code: index === 0 ? 'new_builtin' : 'tenant_admin',
  name,
  is_builtin: index === 0,
  created_at: '2026-11-04T00:00:00Z',
  version: 1,
}));
const MEMBER: MembershipView = {
  id: 'member-1',
  org_id: 'org-1',
  invited_email: 'quality.engineering@example.test',
  status: 'active',
  roles: ROLES.slice(0, 1),
  created_at: '2026-11-04T00:00:00Z',
  updated_at: '2026-11-04T00:00:00Z',
  version: 1,
};

function expectTableSemantics(root: HTMLElement): void {
  const roles = [
    ['table', 'table'],
    ['thead, tbody', 'rowgroup'],
    ['tr', 'row'],
    ['th[scope="col"]', 'columnheader'],
    ['th[scope="row"]', 'rowheader'],
    ['td', 'cell'],
  ] as const;
  for (const [selector, role] of roles) {
    const elements = root.querySelectorAll(selector);
    expect(elements.length).toBeGreaterThan(0);
    for (const element of elements) expect(element.getAttribute('role')).toBe(role);
  }
  for (const label of root.querySelectorAll('.record-label')) {
    expect(label.hasAttribute('aria-hidden')).toBe(false);
  }
}

describe('RoleMatrixComponent responsive records', () => {
  provideLayoutTestStubs();
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [RoleMatrixComponent, MemberListComponent],
      providers: [provideZonelessChangeDetection()],
    });
  });

  async function render() {
    const fixture = TestBed.createComponent(RoleMatrixComponent);
    fixture.componentRef.setInput('matrix', {
      columns: ROLES,
      rows: [{ membership: MEMBER, granted: new Set(['role-0']) }],
    });
    await fixture.whenStable();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  it('keeps unknown built-in and custom names even when a custom code matches a built-in', async () => {
    const { root } = await render();
    expectTableSemantics(root);
    expect(root.querySelector('table[hlmTable]')).not.toBeNull();
    expect(root.querySelector('[hlmTableContainer]')?.getAttribute('tabindex')).toBe('0');
    expect(root.querySelector('[hlmTableContainer]')?.getAttribute('aria-label')).toBe(
      'Organization-wide role matrix',
    );
    const cells = Array.from(root.querySelectorAll('tbody td'));
    expect(cells).toHaveLength(2);
    for (const [index, cell] of cells.entries()) {
      const label = cell.querySelector('.record-label');
      expect(label?.textContent).toBe(ROLES[index]?.name);
      expect(label?.hasAttribute('aria-hidden')).toBe(false);
      const headers = cell.getAttribute('headers')?.split(' ') ?? [];
      expect(headers).toHaveLength(2);
      expect(root.querySelector(`[id="${headers[0]}"]`)?.textContent).toContain(
        MEMBER.invited_email,
      );
      expect(root.querySelector(`[id="${headers[1]}"]`)?.textContent).toBe(ROLES[index]?.name);
    }
    expect(cells[0]?.textContent).toContain('Granted');
    expect(cells[1]?.textContent).toContain('Not granted');
    expect(cells[0]?.querySelector('[data-granted="true"]')?.textContent?.trim()).toBe('Granted');
    expect(cells[1]?.querySelector('[data-granted]')).toBeNull();
  });

  it('uses intrinsic headers and boolean values instead of generic workflow-status minima', async () => {
    const { root } = await render();
    const headers = root.querySelectorAll<HTMLElement>('thead th[data-column-role="status"]');
    expect(headers).toHaveLength(ROLES.length);
    for (const header of headers) {
      expect(header.style.getPropertyValue('min-inline-size')).toBe('min-content');
      expect(header.style.getPropertyValue('inline-size')).toBe('1%');
      expect(header.style.getPropertyValue('max-inline-size')).toBe('none');
      expect(header.className).not.toContain('whitespace-nowrap');
    }
    for (const cell of root.querySelectorAll<HTMLElement>('tbody td')) {
      expect(cell.style.getPropertyValue('min-inline-size')).toBe('0px');
      expect(cell.style.getPropertyValue('inline-size')).toBe('');
      expect(cell.style.getPropertyValue('max-inline-size')).toBe('none');
      expect(cell.querySelector('span[class*="whitespace-nowrap"]')).toBeNull();
    }
  });

  it('keeps nine complete comparison role names without character-count width guesses', async () => {
    const { fixture, root } = await render();
    const roles = Array.from({ length: 9 }, (_, index) => ({
      ...ROLES[0]!,
      id: `comparison-${index}`,
      name: index === 8 ? 'Fully preserved organization role label' : `Role ${index}`,
    }));
    fixture.componentRef.setInput('matrix', {
      columns: roles,
      rows: [{ membership: MEMBER, granted: new Set(['comparison-0']) }],
    });
    await fixture.whenStable();
    const region = root.querySelector('table')?.closest<HTMLElement>('[role="region"]');
    if (!region) throw new Error('Expected the matrix inside its named scroll region');
    expect(region.getAttribute('aria-label')).toBe('Organization-wide role matrix');
    expect(region.tabIndex).toBe(0);
    region.focus();
    expect(document.activeElement).toBe(region);
    const headers = [...root.querySelectorAll<HTMLElement>('thead th[data-column-role="status"]')];
    expect(headers.map((header) => header.textContent)).toEqual(roles.map((role) => role.name));
    expect(root.querySelectorAll('tbody td')).toHaveLength(9);
    for (const header of headers)
      expect(header.style.getPropertyValue('min-inline-size')).toBe('min-content');
    expectTableSemantics(root);
  });

  it('defaults mobile records to granted roles and explicitly expands the full matrix', async () => {
    const { fixture, root } = await render();
    const summary = root.querySelector('[data-members-granted-summary]');
    expect(summary?.textContent).toContain(MEMBER.invited_email);
    expect(summary?.textContent).toContain(ROLES[0]?.name);
    expect(summary?.textContent).not.toContain(ROLES[1]?.name);
    const button = root.querySelector<HTMLButtonElement>('button[aria-controls]');
    if (!button) throw new Error('Expected full-matrix disclosure');
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(root.querySelector('#members-full-matrix')?.classList.contains('@max-5xl:hidden')).toBe(
      true,
    );
    button.click();
    await fixture.whenStable();
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(button.textContent).toContain('Show granted roles only');
    expect(root.querySelector('[data-members-granted-summary]')).toBeNull();
    expect(root.querySelector('#members-full-matrix')?.classList.contains('@max-5xl:hidden')).toBe(
      false,
    );
    const table = root.querySelector('table');
    expect(table?.classList.contains('@max-5xl:min-w-0')).toBe(true);
    expect(table?.classList.contains('@max-5xl:max-w-full')).toBe(true);
    for (const cell of root.querySelectorAll('tbody th, tbody td')) {
      expect(cell.classList.contains('@max-5xl:w-full')).toBe(true);
      expect(cell.classList.contains('@max-5xl:min-w-0')).toBe(true);
      expect(cell.classList.contains('@max-5xl:max-w-full')).toBe(true);
    }
    button.click();
    await fixture.whenStable();
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(root.querySelector('[data-members-granted-summary]')).not.toBeNull();
  });

  it('reveals every role and moves focus to the matrix when asked to compare', async () => {
    const { fixture, root } = await render();
    fixture.componentInstance.reveal();
    await fixture.whenStable();
    const region = root.querySelector<HTMLElement>('#members-full-matrix');
    expect(region?.classList.contains('@max-5xl:hidden')).toBe(false);
    expect(document.activeElement).toBe(region);
  });

  it('names an empty grant set without inventing assigned roles', async () => {
    const { fixture, root } = await render();
    fixture.componentRef.setInput('matrix', {
      columns: ROLES,
      rows: [{ membership: MEMBER, granted: new Set<string>() }],
    });
    await fixture.whenStable();
    const summary = root.querySelector('[data-members-granted-summary]');
    expect(summary?.textContent).toContain('No roles assigned');
    for (const role of ROLES) expect(summary?.textContent).not.toContain(role.name);
  });
  it('keeps role catalogue unavailability distinct from an empty membership list', async () => {
    const { fixture, root } = await render();
    fixture.componentRef.setInput('matrix', { columns: [], rows: [] });
    await fixture.whenStable();
    expect(root.querySelector('[hlmAlert][role="status"]')?.textContent).toContain(
      'Role catalogue unavailable',
    );
    expect(root.querySelector('table')).toBeNull();
    fixture.componentRef.setInput('matrix', { columns: ROLES, rows: [] });
    await fixture.whenStable();
    expect(root.querySelector('table')).not.toBeNull();
    expect(root.querySelector('[hlmAlert][role="status"]')).toBeNull();
    const progress = root.querySelector('app-live-status [role="status"][aria-live="polite"]');
    expect(progress?.textContent?.trim()).toBe('');
  });

  it('gives member-directory values corresponding headers and narrow record labels', async () => {
    const fixture = TestBed.createComponent(MemberListComponent);
    fixture.componentRef.setInput('members', [MEMBER]);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelectorAll('[role="table"]')).toHaveLength(1);
    const identity = root.querySelector('td[data-column-kind="email"]');
    expect(identity?.querySelector('[data-member-view]')?.textContent).toContain(
      MEMBER.invited_email,
    );
    expect(identity?.getAttribute('data-column-priority')).toBe('primary');
    expect(root.querySelectorAll('thead th')).toHaveLength(4);
    expect(root.querySelector('table')?.classList.contains('eg-table-layout')).toBe(true);
    expect(root.querySelector('.role-name')?.textContent).toBe(ROLES[0]?.name);
    expect(root.querySelector('.mutation')).toBeNull();
  });
});
