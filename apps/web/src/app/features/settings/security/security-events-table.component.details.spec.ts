import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { SecurityEventRow } from '../../../core/data/security-events-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SecurityEventsTableComponent } from './security-events-table.component';

provideLayoutTestStubs();

const row: SecurityEventRow = {
  id: 'event-9',
  type: 'support_access',
  severity: 'warning',
  actor: { kind: 'user', id: 'actor-9' },
  details: { support_grant_id: 'grant-9', attempts: 3 },
  request_id: 'request-9',
  project_id: 'project-9',
  created_at: '2026-11-01T00:00:00Z',
};

describe('Security event details', () => {
  afterEach(() => TestBed.resetTestingModule());

  async function open(supportLink: readonly string[] | null) {
    TestBed.configureTestingModule({
      imports: [SecurityEventsTableComponent],
      providers: [provideZonelessChangeDetection(), provideRouter([])],
    });
    const fixture = TestBed.createComponent(SecurityEventsTableComponent);
    fixture.componentRef.setInput('rows', [row]);
    fixture.componentRef.setInput('supportLink', supportLink);
    await fixture.whenStable();
    (fixture.nativeElement as HTMLElement)
      .querySelector<HTMLButtonElement>('[data-security-view]')!
      .click();
    return vi.waitFor(() => {
      const found = document.querySelector<HTMLElement>('[role="dialog"]');
      if (!found) throw new Error('Expected event dialog');
      return found;
    });
  }

  it('lists the event, request, project and detail values and links the support grant', async () => {
    const dialog = await open(['/orgs', 'org1', 'settings', 'support-access']);
    for (const value of ['event-9', 'request-9', 'project-9', 'actor-9', 'grant-9']) {
      expect(dialog.textContent).toContain(value);
    }
    expect(
      [...dialog.querySelectorAll('[data-security-detail]')].map((field) =>
        field.textContent?.replace(/\s+/g, ' ').trim(),
      ),
    ).toEqual([expect.stringContaining('Support grantgrant-9'), 'attempts3']);
    expect(dialog.querySelector('[data-security-grant-link]')?.getAttribute('href')).toBe(
      '/orgs/org1/settings/support-access',
    );
  });

  it('offers no grant link when Support access is closed to the caller', async () => {
    const dialog = await open(null);
    expect(dialog.textContent).toContain('grant-9');
    expect(dialog.querySelector('[data-security-grant-link]')).toBeNull();
  });
});
