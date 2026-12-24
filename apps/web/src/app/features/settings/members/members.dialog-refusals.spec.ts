// Each test fails without the behaviour it names: a refusal shows its request id in the dialog
// only when the error carries one, and a throttled or unavailable refusal shows its code and
// server message once, with the request id left to the retry panel.
import { InteractivityChecker } from '@angular/cdk/a11y';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { MembershipView } from '@evidgate/sdk';
import { MembersDataService } from '../../../core/data/members-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { CancelInviteDialogComponent } from './cancel-invite-dialog.component';
import { InviteDialogComponent } from './invite-dialog.component';
import { MembersStore } from './members.store';
import { MEMBERS_DESKTOP } from './members-page.test-fixtures';
import { RemoveDialogComponent } from './remove-dialog.component';
import { ResendInviteDialogComponent } from './resend-invite-dialog.component';

const MEMBER: MembershipView = {
  id: 'pending-1',
  org_id: 'org1',
  invited_email: 'new@example.test',
  status: 'pending',
  roles: [],
  created_at: '2026-10-25T00:00:00Z',
  updated_at: '2026-10-25T00:00:00Z',
  version: 1,
};

function refusal(
  kind: ApiErrorKind,
  status: number,
  code: string,
  message: string,
  requestId: string | null,
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code,
    message,
    requestId,
    retryable: kind === 'unavailable' || kind === 'rate_limited',
    details: [],
    retryAfterSeconds: kind === 'rate_limited' ? 30 : null,
  });
}

type DialogKind = 'invite' | 'remove' | 'resend' | 'cancel';

const flush = () => new Promise<void>((resolve) => setTimeout(resolve, 0));

describe('Members dialog refusals', () => {
  let opener: HTMLButtonElement;

  beforeEach(() => {
    opener = document.createElement('button');
    document.body.append(opener);
  });

  afterEach(() => {
    TestBed.resetTestingModule();
    opener.remove();
    vi.restoreAllMocks();
  });

  async function openDialog(kind: DialogKind, error: ApiRequestError): Promise<HTMLElement> {
    const reject = () => Promise.reject(error);
    const data = {
      listMemberships: vi.fn().mockResolvedValue({ items: [MEMBER], next_cursor: null }),
      listRoles: vi.fn().mockResolvedValue([]),
      listPermissions: vi.fn().mockResolvedValue([]),
      getMembership: vi.fn().mockResolvedValue(MEMBER),
      invite: vi.fn(reject),
      remove: vi.fn(reject),
      resendInvite: vi.fn(reject),
      cancelInvite: vi.fn(reject),
    };
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        MEMBERS_DESKTOP,
        MembersStore,
        { provide: MembersDataService, useValue: data },
        { provide: SessionStore, useValue: { has: () => true } },
      ],
    });
    vi.spyOn(TestBed.inject(InteractivityChecker), 'isVisible').mockReturnValue(true);
    await TestBed.inject(MembersStore).load('org1');
    const fixture = createDialog(kind);
    fixture.detectChanges();
    open(fixture, kind);
    fixture.detectChanges();
    await fixture.whenStable();
    if (kind === 'invite') {
      const email = document.querySelector<HTMLInputElement>('#members-invite-email');
      if (!email) throw new Error('email input missing');
      email.value = 'new@example.test';
      email.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    }
    document.querySelector<HTMLButtonElement>('[data-members-submit]')?.click();
    await flush();
    fixture.detectChanges();
    await fixture.whenStable();
    return document.body;
  }

  type DialogComponent =
    | InviteDialogComponent
    | RemoveDialogComponent
    | ResendInviteDialogComponent
    | CancelInviteDialogComponent;

  function createDialog(kind: DialogKind): ComponentFixture<DialogComponent> {
    if (kind === 'invite') return TestBed.createComponent(InviteDialogComponent);
    if (kind === 'remove') return TestBed.createComponent(RemoveDialogComponent);
    if (kind === 'resend') return TestBed.createComponent(ResendInviteDialogComponent);
    return TestBed.createComponent(CancelInviteDialogComponent);
  }

  function open(fixture: ComponentFixture<DialogComponent>, kind: DialogKind): void {
    if (kind === 'invite') {
      (fixture.componentInstance as InviteDialogComponent).open(opener);
      return;
    }
    (
      fixture.componentInstance as
        RemoveDialogComponent | ResendInviteDialogComponent | CancelInviteDialogComponent
    ).open(MEMBER, opener);
  }

  const occurrences = (text: string | null | undefined, needle: string): number =>
    (text ?? '').split(needle).length - 1;

  it.each(['invite', 'remove', 'resend', 'cancel'] as const)(
    'shows a %s refusal’s request id once, and none when the error has none',
    async (kind) => {
      const withId = await openDialog(
        kind,
        refusal('conflict', 409, 'not_allowed', 'The server refused this change.', 'req-fit-1'),
      );
      const dialogs = withId.querySelectorAll('[role="dialog"], [role="alertdialog"]');
      expect(dialogs.length).toBe(1);
      const dialog = dialogs[0] as HTMLElement;
      expect(dialog.textContent).toContain('The server refused this change.');
      expect(dialog.textContent).toContain('not_allowed');
      const ids = dialog.querySelectorAll('[data-request-id]');
      expect(ids).toHaveLength(1);
      expect(ids[0]?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Request ID: req-fit-1');

      TestBed.resetTestingModule();
      const withoutId = await openDialog(
        kind,
        refusal('forbidden', 403, 'not_allowed', 'Permission denied by the server.', null),
      );
      const bare = withoutId.querySelector('[role="dialog"], [role="alertdialog"]') ?? withoutId;
      expect(bare.textContent).toContain('Permission denied by the server.');
      expect(bare.querySelector('[data-request-id]')).toBeNull();
      expect(bare.querySelector('app-settings-request-id')?.textContent).toBe('');
    },
  );

  it.each([
    ['rate_limited', 429],
    ['unavailable', 503],
  ] as const)(
    'shows the code and message of a %s invite refusal once and the request id in the retry panel',
    async (kind, status) => {
      const error = refusal(
        kind,
        status,
        'refusal_code',
        'The server refused this invite.',
        'req-fit-2',
      );
      const root = await openDialog('invite', error);
      const dialog = root.querySelector('[role="dialog"]') as HTMLElement;
      expect(dialog).not.toBeNull();
      expect(occurrences(dialog.textContent, 'refusal_code')).toBe(1);
      expect(occurrences(dialog.textContent, 'The server refused this invite.')).toBe(1);
      expect(dialog.querySelectorAll('[data-members-error-code]')).toHaveLength(1);
      expect(dialog.querySelector('[data-members-error-code]')?.textContent?.trim()).toBe(
        'refusal_code',
      );
      expect(dialog.querySelector('app-retry-after')).not.toBeNull();
      expect(occurrences(dialog.textContent, 'req-fit-2')).toBe(1);
      expect(dialog.querySelector('[data-request-id]')).toBeNull();
    },
  );
});
