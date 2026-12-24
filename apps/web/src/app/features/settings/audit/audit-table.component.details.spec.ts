import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { AuditEntryDto } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { entry } from './audit-page.test-support';
import { AuditTableComponent } from './audit-table.component';

provideLayoutTestStubs();

describe('AuditTableComponent event details', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      imports: [AuditTableComponent],
      providers: [provideZonelessChangeDetection(), provideRouter([])],
    }),
  );
  afterEach(() => TestBed.resetTestingModule());

  async function open(row: AuditEntryDto, supportLink: readonly string[] | null = null) {
    const fixture = TestBed.createComponent(AuditTableComponent);
    fixture.componentRef.setInput('rows', [row]);
    fixture.componentRef.setInput('supportLink', supportLink);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    root.querySelector<HTMLButtonElement>('[data-audit-view]')!.click();
    const dialog = await vi.waitFor(() => {
      const found = document.querySelector<HTMLElement>('[role="dialog"]');
      if (!found) throw new Error('Expected audit dialog');
      return found;
    });
    return { root, dialog };
  }

  it('shows both hashes and never prints metadata beyond the support grant', async () => {
    const { dialog } = await open(
      entry('changed', {
        before_hash: 'hash-before',
        after_hash: 'hash-after',
        metadata: { reason: 'Asked by jane@example.test' },
      }),
    );
    expect(dialog.textContent).toContain('hash-before');
    expect(dialog.textContent).toContain('hash-after');
    expect(dialog.textContent).not.toContain('jane@example.test');
  });

  const support = () => entry('support', { metadata: { support_grant_id: 'grant-7' } });

  it('links a support row to its grant when the caller can open Support access', async () => {
    const { root, dialog } = await open(support(), ['/orgs', 'org1', 'settings', 'support-access']);
    for (const scope of [root, dialog]) {
      expect(scope.querySelector('[data-audit-grant-link]')?.getAttribute('href')).toBe(
        '/orgs/org1/settings/support-access',
      );
    }
  });

  it('keeps the grant id and offers no link when Support access is closed to the caller', async () => {
    const { root, dialog } = await open(support());
    expect(dialog.textContent).toContain('grant-7');
    expect(root.querySelector('[data-audit-grant-link]')).toBeNull();
    expect(dialog.querySelector('[data-audit-grant-link]')).toBeNull();
  });
});
