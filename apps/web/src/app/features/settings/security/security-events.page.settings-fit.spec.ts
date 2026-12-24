import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { SecurityEventItem } from '@evidgate/sdk';
import { SecurityEventsDataService } from '../../../core/data/security-events-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SecurityEventsPage } from './security-events.page';

provideLayoutTestStubs();

function event(id: string, changes: Partial<SecurityEventItem> = {}): SecurityEventItem {
  return {
    id,
    type: 'support_access',
    severity: 'critical',
    actor: { kind: 'platform_operator', id: `actor-${id}` },
    details: { support_grant_id: `grant-${id}` },
    created_at: '2026-11-01T00:00:00Z',
    ...changes,
  };
}

describe('SecurityEventsPage header actions and filters', () => {
  const list = vi.fn<SecurityEventsDataService['list']>();
  let permissions: (code: string) => boolean;

  beforeEach(() => {
    permissions = () => false;
    list.mockReset().mockResolvedValue({
      items: [event('newest'), event('older', { severity: 'info', type: 'auth_failure' })],
      next_cursor: null,
    });
    TestBed.configureTestingModule({
      imports: [SecurityEventsPage],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: SecurityEventsDataService, useValue: { list } },
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'org1', name: 'Acme' }),
            has: (code: string) => permissions(code),
          },
        },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function render() {
    const fixture = TestBed.createComponent(SecurityEventsPage);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const inspect = () => root.querySelector<HTMLButtonElement>('[data-security-inspect]');
    return { fixture, root, inspect };
  }

  it('inspects the newest loaded event and returns focus to the header button', async () => {
    const { inspect } = await render();
    expect(inspect()?.disabled).toBe(false);
    inspect()!.focus();
    inspect()!.click();
    const dialog = await vi.waitFor(() => {
      const found = document.querySelector<HTMLElement>('[role="dialog"]');
      if (!found) throw new Error('Expected event dialog');
      return found;
    });
    expect(dialog.textContent).toContain('grant-newest');
    expect(dialog.textContent).not.toContain('grant-older');
    expect(dialog.textContent).toContain('Platform staff');
    expect(dialog.querySelector('[data-security-grant-link]')).toBeNull();
    dialog.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }),
    );
    await vi.waitFor(() => expect(document.querySelector('[role="dialog"]')).toBeNull());
    await vi.waitFor(() => expect(document.activeElement).toBe(inspect()));
  });

  it('disables the inspect action with its reason when the page holds no event', async () => {
    list.mockResolvedValue({ items: [], next_cursor: null });
    const { root, inspect } = await render();
    expect(inspect()?.disabled).toBe(true);
    const reason = inspect()?.getAttribute('aria-describedby');
    expect(root.querySelector(`#${reason}`)?.textContent).toContain(
      'No event to inspect on this page.',
    );
  });

  it('offers no header action after a failed load', async () => {
    permissions = () => true;
    list.mockRejectedValue(
      new ApiRequestError({
        kind: 'unavailable',
        status: 503,
        code: 'down',
        message: 'Down',
        requestId: null,
        retryable: true,
        retryAfterSeconds: null,
        details: [],
      }),
    );
    const { root, inspect } = await render();
    expect(inspect()).toBeNull();
    expect(root.querySelector('[data-security-audit-link]')).toBeNull();
  });

  it('links to the Audit log only for a caller who may read it', async () => {
    const closed = await render();
    expect(closed.root.querySelector('[data-security-audit-link]')).toBeNull();
    permissions = (code) => code === 'audit:read';
    const open = await render();
    expect(open.root.querySelector('[data-security-audit-link]')?.getAttribute('href')).toBe(
      '/orgs/org1/settings/audit',
    );
  });

  it('counts the loaded page per severity and narrows the request to the chosen one', async () => {
    const { fixture, root } = await render();
    const trigger = root.querySelector<HTMLButtonElement>('#security-severity')!;
    trigger.click();
    await fixture.whenStable();
    const options = [...document.querySelectorAll<HTMLElement>('[role="option"]')];
    expect(options.map((option) => option.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'All severities 2',
      'Info 1',
      'Warning 0',
      'Critical 1',
    ]);
    options[3]!.click();
    await fixture.whenStable();
    root.querySelector<HTMLButtonElement>('[data-security-apply]')!.click();
    await fixture.whenStable();
    expect(list.mock.lastCall?.[1]).toMatchObject({ severity: 'critical' });
  });
});
