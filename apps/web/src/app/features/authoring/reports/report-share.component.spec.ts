import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { TestReportShareDto, TestReportShareListResponse } from '@evidgate/sdk';
import { vi } from 'vitest';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ReportAnnouncer } from '../../../shared/ui/report-document/report-announcer';
import { ReportShareComponent } from './report-share.component';

provideLayoutTestStubs();

const TOKEN = 'tok-AbC_123';

function row(id: string, status: TestReportShareDto['status'] = 'active'): TestReportShareDto {
  return {
    share_id: id,
    status,
    created_at: '2026-11-01T12:00:00Z',
    expires_at: '2026-12-01T12:00:00Z',
    revoked_at: status === 'revoked' ? '2026-11-02T12:00:00Z' : null,
  };
}

function page(...rows: TestReportShareDto[]): TestReportShareListResponse {
  return { items: rows, next_cursor: null };
}

function failure(kind: ApiErrorKind, status: number): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Server says ' + kind,
    requestId: 'req-1',
    retryable: false,
    details: [],
    retryAfterSeconds: null,
  });
}

const created = {
  share_id: 's-new',
  token: TOKEN,
  created_at: '2026-11-01T12:00:00Z',
  expires_at: '2026-12-01T12:00:00Z',
};

describe('ReportShareComponent', () => {
  const listShares = vi.fn<ReportsDataService['listShares']>();
  const createShare = vi.fn<ReportsDataService['createShare']>();
  const revokeShare = vi.fn<ReportsDataService['revokeShare']>();
  const desktop = signal(true);
  let fixture: ComponentFixture<ReportShareComponent>;

  async function settle(): Promise<void> {
    for (let turn = 0; turn < 3; turn++) {
      await fixture.whenStable();
      await new Promise((done) => setTimeout(done));
    }
  }

  const host = (): HTMLElement => fixture.nativeElement as HTMLElement;

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ReportShareComponent);
    fixture.componentRef.setInput('projectId', 'p1');
    fixture.componentRef.setInput('reportId', 'r1');
    fixture.componentRef.setInput('language', 'vi');
    document.body.append(host());
    await settle();
  }

  const find = <T extends HTMLElement = HTMLButtonElement>(selector: string): T | null =>
    document.body.querySelector<T>(selector);

  async function press(selector: string): Promise<void> {
    const target = find(selector);
    if (!target) throw new Error('nothing matches ' + selector);
    target.focus();
    target.click();
    await settle();
  }

  async function setDays(value: string): Promise<void> {
    const input = find<HTMLInputElement>('#report-share-days');
    if (!input) throw new Error('no days input');
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  const text = (selector: string): string => find<HTMLElement>(selector)?.textContent ?? '';

  beforeEach(() => {
    listShares.mockReset().mockResolvedValue(page(row('s1')));
    createShare.mockReset().mockResolvedValue(created);
    revokeShare.mockReset().mockResolvedValue(undefined);
    desktop.set(true);
    localStorage.clear();
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ReportAnnouncer,
        { provide: ReportsDataService, useValue: { listShares, createShare, revokeShare } },
        { provide: SessionStore, useValue: { onSessionEnd: () => () => undefined } },
        {
          provide: NarrowMutationPolicy,
          useValue: {
            canMutate: desktop,
            narrow: computed(() => !desktop()),
            allowsMutation: () => desktop(),
          },
        },
      ],
    });
  });

  afterEach(() => {
    host().remove();
    fixture.destroy();
  });

  it('Panel_NoLinks_ShowsEmptyStateAndReadsThisReportOnly', async () => {
    listShares.mockResolvedValue(page());

    await render();

    expect(text('app-empty-pattern')).toContain('No share links yet');
    expect(listShares).toHaveBeenCalledWith('p1', 'r1', { limit: 20 }, expect.anything());
    expect(createShare).not.toHaveBeenCalled();
  });

  it('Create_DefaultLifetime_ShowsTheLinkOnceAndKeepsNoToken', async () => {
    await render();

    await press('[data-share-new]');
    expect(text('[data-share-disclosure]')).toContain('without signing in');
    expect(find<HTMLInputElement>('#report-share-days')?.value).toBe('30');
    await press('[data-share-submit]');

    expect(createShare).toHaveBeenCalledWith(
      'p1',
      'r1',
      { expires_in_days: 30 },
      expect.anything(),
    );
    expect(find<HTMLInputElement>('[data-testid="reveal-value"]')?.value).toContain(
      `shared/report#${TOKEN}`,
    );
    expect(listShares).toHaveBeenCalledTimes(2);

    await press('[data-testid="reveal-dismiss"]');

    expect(find('[data-share-create-dialog]')).toBeNull();
    expect(document.body.innerHTML).not.toContain(TOKEN);
    const values = [...document.body.querySelectorAll('input')].map((input) => input.value);
    expect(values.join()).not.toContain(TOKEN);
    expect(JSON.stringify({ ...localStorage, ...sessionStorage })).not.toContain(TOKEN);
    expect(document.activeElement).toBe(find('[data-share-new]'));
  });

  it.each(['0', '91', '1.5', ''])(
    'Create_LifetimeOf_%s_IsRefusedWithoutARequest',
    async (value) => {
      await render();
      await press('[data-share-new]');

      await setDays(value);
      await press('[data-share-submit]');

      expect(createShare).not.toHaveBeenCalled();
      expect(text('[data-share-create-dialog]')).toContain('Enter a whole number of days');
    },
  );

  it('Create_LongestLifetime_IsSent', async () => {
    await render();
    await press('[data-share-new]');

    await setDays('90');
    await press('[data-share-submit]');

    expect(createShare).toHaveBeenCalledWith(
      'p1',
      'r1',
      { expires_in_days: 90 },
      expect.anything(),
    );
  });

  it('Create_ShortestLifetime_IsSent', async () => {
    await render();
    await press('[data-share-new]');

    await setDays('1');
    await press('[data-share-submit]');

    expect(createShare).toHaveBeenCalledWith('p1', 'r1', { expires_in_days: 1 }, expect.anything());
  });

  it('Panel_SecondPage_NextAndPreviousWalkTheCursor', async () => {
    listShares
      .mockResolvedValueOnce({ items: [row('s1')], next_cursor: 'c1' })
      .mockResolvedValueOnce({ items: [row('s2')], next_cursor: null })
      .mockResolvedValueOnce({ items: [row('s1')], next_cursor: 'c1' });
    await render();

    await press('[data-page="next"]');

    expect(listShares).toHaveBeenLastCalledWith(
      'p1',
      'r1',
      { limit: 20, cursor: 'c1' },
      expect.anything(),
    );
    expect(
      [...document.body.querySelectorAll<HTMLElement>('[data-share-row]')].map(
        (cell) => cell.dataset['shareRow'],
      ),
    ).toEqual(['s2']);

    await press('[data-page="previous"]');

    expect(listShares).toHaveBeenLastCalledWith('p1', 'r1', { limit: 20 }, expect.anything());
    expect(
      [...document.body.querySelectorAll<HTMLElement>('[data-share-row]')].map(
        (cell) => cell.dataset['shareRow'],
      ),
    ).toEqual(['s1']);
  });

  it('Create_PressedTwice_SendsOneRequest', async () => {
    createShare.mockReturnValue(new Promise(() => undefined));
    await render();
    await press('[data-share-new]');

    await press('[data-share-submit]');
    await press('[data-share-submit]');

    expect(createShare).toHaveBeenCalledTimes(1);
  });

  it('Create_AnswerUnknown_RereadsTheListAndBlocksAnotherIssue', async () => {
    createShare.mockRejectedValue(failure('network', 0));
    await render();
    await press('[data-share-new]');

    await press('[data-share-submit]');
    await press('[data-share-submit]');

    expect(text('[data-share-create-error]')).toContain('not known whether the link was created');
    expect(createShare).toHaveBeenCalledTimes(1);
    expect(listShares).toHaveBeenCalledTimes(2);
  });

  it('Create_Refused_SaysWhyAndCanBeSentAgain', async () => {
    createShare.mockRejectedValueOnce(failure('forbidden', 403));
    await render();
    await press('[data-share-new]');

    await press('[data-share-submit]');
    expect(text('[data-share-create-error]')).toContain('no longer have permission');
    await press('[data-share-submit]');

    expect(createShare).toHaveBeenCalledTimes(2);
    expect(listShares).toHaveBeenCalledTimes(2);
  });

  it('Revoke_Confirmed_RevokesThatLinkAndMovesFocusToTheHeading', async () => {
    listShares.mockResolvedValueOnce(page(row('s1'))).mockResolvedValue(page(row('s1', 'revoked')));
    await render();

    await press('[data-share-revoke]');
    expect(revokeShare).not.toHaveBeenCalled();
    await press('[data-share-confirm]');

    expect(revokeShare).toHaveBeenCalledWith('p1', 'r1', 's1', expect.anything());
    expect(find('[data-share-revoke-dialog]')).toBeNull();
    expect(find('[data-share-revoke]')).toBeNull();
    expect(document.activeElement).toBe(find('#report-share-title'));
    expect(TestBed.inject(ReportAnnouncer).message()).toBe('Share link revoked');
  });

  it('Revoke_Kept_SendsNothingAndReturnsFocus', async () => {
    await render();

    await press('[data-share-revoke]');
    await press('[data-share-keep]');

    expect(revokeShare).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(find('[data-share-revoke]'));
  });

  it('Revoke_Refused_KeepsTheDialogWithTheReason', async () => {
    revokeShare.mockRejectedValue(failure('not_found', 404));
    await render();

    await press('[data-share-revoke]');
    await press('[data-share-confirm]');

    expect(text('[data-share-revoke-error]')).toContain('no longer exists');
    expect(find('[data-share-revoke-dialog]')).not.toBeNull();
    // The row on screen is stale, so the list is read again.
    expect(listShares).toHaveBeenCalledTimes(2);
  });

  it('Panel_ExpiredAndRevokedLinks_OfferNoRevoke', async () => {
    listShares.mockResolvedValue(page(row('s1', 'expired'), row('s2', 'revoked')));

    await render();

    expect(document.body.querySelectorAll('[data-share-row]').length).toBeGreaterThan(0);
    expect(find('[data-share-revoke]')).toBeNull();
  });

  it('Panel_ListForbidden_ShowsForbiddenAndNoCreate', async () => {
    listShares.mockRejectedValue(failure('forbidden', 403));

    await render();

    expect(find('app-forbidden-pattern')).not.toBeNull();
    expect(find('[data-share-new]')).toBeNull();
  });

  it('Panel_NarrowViewport_OffersNoMutation', async () => {
    desktop.set(false);

    await render();

    expect(find('[data-share-new]')).toBeNull();
    expect(find('[data-share-revoke]')).toBeNull();
    expect(document.body.querySelectorAll('[data-share-row]').length).toBeGreaterThan(0);
  });

  it('Create_Disclosure_NamesEveryPublicCategory', async () => {
    await render();

    await press('[data-share-new]');

    const disclosure = text('[data-share-disclosure]').replace(/\s+/g, ' ');
    for (const category of [
      'strategy and environment text',
      'picked for the scope',
      'Requirement references and titles',
      'which test cases cover them',
      'Feature names',
      'codes, titles, descriptions, preconditions',
      'data and expected result of each step',
      'checklist items',
      'release decision with its reasons',
      'counts of manual results',
    ]) {
      expect(disclosure).toContain(category);
    }
  });

  it('Create_TypingAfterAnUnknownOutcome_CannotIssueASecondLink', async () => {
    createShare.mockRejectedValue(failure('timeout', 0));
    await render();
    await press('[data-share-new]');
    await press('[data-share-submit]');

    await setDays('10');
    await press('[data-share-submit]');

    expect(find<HTMLInputElement>('#report-share-days')?.readOnly).toBe(true);
    expect(text('[data-share-create-error]')).toContain('not known whether');
    expect(createShare).toHaveBeenCalledTimes(1);
  });

  it('Panel_ListHeaders_NameTheTimeZone', async () => {
    await render();

    const table = text('app-data-table');
    expect(table).toContain('Created (UTC)');
    expect(table).toContain('Expires (UTC)');
  });

  it('Create_CopyFails_SaysHowToCopyByHand', async () => {
    const clipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: () => Promise.reject(new Error('denied')) },
    });
    await render();
    await press('[data-share-new]');
    await press('[data-share-submit]');

    await press('[data-testid="reveal-copy"]');

    expect(text('[data-testid="reveal-copy-status"]')).toContain(
      'select and copy the link manually',
    );
    if (clipboard) Object.defineProperty(navigator, 'clipboard', clipboard);
    else Reflect.deleteProperty(navigator, 'clipboard');
  });
});
