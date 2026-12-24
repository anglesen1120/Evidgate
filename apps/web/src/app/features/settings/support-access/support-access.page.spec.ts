import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SupportGrantsDataService } from '../../../core/data/support-grants-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SupportAccessPage } from './support-access.page';
import {
  apiFailure,
  fakeSupportData,
  fakeSupportSession,
  grantPage,
  supportGrant,
  supportProviders,
  type FakeSupportSession,
} from './support-access.test-support';

provideLayoutTestStubs();

class SupportPageHarness extends ComponentHarness {
  static hostSelector = 'app-support-access-page';
  private readonly root = this.documentRootLocatorFactory();
  readonly content = async () => (await this.host()).text();
  readonly cards = this.locatorForAll('[data-support-grant]');
  readonly approveButtons = this.locatorForAll('[data-support-approve]');
  readonly revokeButtons = this.locatorForAll('[data-support-revoke]');
  readonly permissionReasons = this.locatorForAll('[data-support-permission-reason]');
  readonly next = this.locatorFor('app-data-table-pager [data-page="next"]');
  readonly retry = this.locatorFor('app-error-pattern button');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly dialog = this.root.locatorForOptional('[data-support-dialog]');
  readonly stale = this.root.locatorForOptional('[data-support-stale]');
  readonly submit = this.root.locatorFor('[data-support-submit]');
  readonly cancel = this.root.locatorFor('[data-support-cancel]');
  readonly errorSummary = this.root.locatorFor('[data-support-error]');
  readonly reloadFromDialog = this.root.locatorFor('[data-support-reload]');
  readonly refreshFailed = this.root.locatorForOptional('[data-support-refresh-failed]');
}

describe('SupportAccessPage', () => {
  const data = fakeSupportData();
  let session: FakeSupportSession;
  const wide = signal(true);

  beforeEach(() => {
    wide.set(true);
    data.list.mockReset().mockResolvedValue(grantPage([supportGrant()]));
    data.approve.mockReset().mockResolvedValue(undefined);
    data.revoke.mockReset().mockResolvedValue(undefined);
    session = fakeSupportSession();
    TestBed.configureTestingModule({
      imports: [SupportAccessPage],
      providers: [
        provideZonelessChangeDetection(),
        { provide: SupportGrantsDataService, useValue: data },
        ...supportProviders(session, wide),
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function render() {
    const fixture = TestBed.createComponent(SupportAccessPage);
    document.body.append(fixture.nativeElement as HTMLElement);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, SupportPageHarness);
    return { fixture, harness };
  }

  it('lists every state and offers only the decisions the server accepts for it', async () => {
    data.list.mockResolvedValue(
      grantPage([
        supportGrant({ id: 'a', state: 'requested' }),
        supportGrant({ id: 'b', state: 'approved' }),
        supportGrant({ id: 'c', state: 'revoked' }),
        supportGrant({ id: 'd', state: 'expired' }),
      ]),
    );
    const { fixture, harness } = await render();
    const texts = await Promise.all((await harness.cards()).map((card) => card.text()));
    const offered = [
      ...(fixture.nativeElement as HTMLElement).querySelectorAll('[data-support-grant]'),
    ].map((card) => [
      card.getAttribute('data-support-grant'),
      card.querySelector('[data-support-approve]') !== null,
      card.querySelector('[data-support-revoke]') !== null,
    ]);
    expect(offered).toEqual([
      ['a', true, true],
      ['b', false, true],
      ['c', false, false],
      ['d', false, false],
    ]);
    expect(texts[0]).toContain('Waiting for approval');
    expect(texts[1]).toContain('Approved');
    expect(texts[2]).toContain('Revoked');
    expect(texts[3]).toContain('Expired');
    expect(data.list).toHaveBeenCalledWith(
      'org-1',
      { limit: 20, cursor: undefined },
      expect.anything(),
    );
  });

  it('says what each scope allows, and marks an unknown one with its raw code', async () => {
    data.list.mockResolvedValue(
      grantPage([
        supportGrant({
          scopes: ['project:read', 'billing:write', 'diagnostics:attach'],
          project_ids: ['project-1', 'project-unknown'],
        }),
      ]),
    );
    const { fixture, harness } = await render();
    const text = await harness.content();
    expect(text).toContain('Evidgate support can read the named projects');
    expect(text).toContain("Evidgate support can change the organization's plan");
    expect(text).toContain('Storefront web');
    expect(text).toContain('project-unknown');
    expect(text).toContain('operator-1');
    expect(text).toContain('Investigate a failing upload.');
    const unknown = (fixture.nativeElement as HTMLElement).querySelector(
      '[data-support-scope="diagnostics:attach"]',
    );
    expect(unknown?.textContent).toContain('diagnostics:attach');
    expect(unknown?.textContent).toContain('Unrecognized permission');
  });

  it('does not claim project access for a grant that names no project', async () => {
    data.list.mockResolvedValue(grantPage([supportGrant({ project_ids: [] })]));
    const { harness } = await render();
    const text = await harness.content();
    expect(text).toContain('project data stays closed');
    expect(text).not.toContain('can read the named projects');
  });

  it('shows the empty state', async () => {
    data.list.mockResolvedValue(grantPage([]));
    const { harness } = await render();
    expect(await harness.content()).toContain('No support requests');
    expect(await harness.cards()).toHaveLength(0);
  });

  it('shows loading until the first page arrives', () => {
    data.list.mockReturnValue(new Promise(() => undefined));
    const fixture = TestBed.createComponent(SupportAccessPage);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.getAttribute('data-support-phase')).toBe('loading');
    expect(root.querySelector('app-loading-pattern')).not.toBeNull();
    expect(root.textContent).toContain('Loading support requests');
  });

  it('shows the refusal when reading is forbidden', async () => {
    data.list.mockRejectedValue(apiFailure({ kind: 'forbidden', status: 403, code: 'forbidden' }));
    const { harness } = await render();
    expect(await harness.forbidden()).not.toBeNull();
    expect(await harness.cards()).toHaveLength(0);
  });

  it('reloads after a failed read', async () => {
    data.list.mockRejectedValueOnce(
      apiFailure({ kind: 'unavailable', status: 503, retryable: true }),
    );
    const { harness } = await render();
    await (await harness.retry()).click();
    expect(data.list).toHaveBeenCalledTimes(2);
    expect(await harness.cards()).toHaveLength(1);
  });

  it('pages with the server cursor', async () => {
    data.list.mockImplementation((_org, { cursor }) =>
      Promise.resolve(
        cursor === 'next-1'
          ? grantPage([supportGrant({ id: 'older', state: 'expired' })])
          : grantPage([supportGrant()], 'next-1'),
      ),
    );
    const { harness } = await render();
    await (await harness.next()).click();
    expect(data.list).toHaveBeenLastCalledWith(
      'org-1',
      { limit: 20, cursor: 'next-1' },
      expect.anything(),
    );
    const cards = await harness.cards();
    expect(cards).toHaveLength(1);
    expect(await cards[0]?.getAttribute('data-support-grant')).toBe('older');
  });

  it('repeats the grant in the confirmation and sends nothing before it', async () => {
    const { harness } = await render();
    await (await harness.approveButtons())[0]?.click();
    const dialog = await (await harness.dialog())?.text();
    expect(dialog).toContain('Acme QA');
    expect(dialog).toContain('operator-1');
    expect(dialog).toContain('Storefront web');
    expect(dialog).toContain('Evidgate support can read the named projects');
    expect(dialog).toContain('Access ends');
    expect(await (await harness.cancel()).isFocused()).toBe(true);
    await (await harness.cancel()).click();
    expect(await harness.dialog()).toBeNull();
    expect(await (await harness.approveButtons())[0]?.isFocused()).toBe(true);
    expect(data.approve).not.toHaveBeenCalled();
  });

  it('approves once, reloads and moves focus to the card', async () => {
    const { harness } = await render();
    data.list.mockResolvedValue(grantPage([supportGrant({ state: 'approved' })]));
    await (await harness.approveButtons())[0]?.click();
    await (await harness.submit()).click();
    expect(data.approve).toHaveBeenCalledTimes(1);
    expect(data.approve.mock.calls[0]?.[0]).toBe('grant-1');
    expect(await harness.dialog()).toBeNull();
    expect(await harness.content()).toContain('Support access approved.');
    expect(await harness.approveButtons()).toHaveLength(0);
    expect(await (await harness.cards())[0]?.isFocused()).toBe(true);
  });

  it('sends one request for a double click', async () => {
    data.approve.mockReturnValue(new Promise(() => undefined));
    const { harness } = await render();
    await (await harness.approveButtons())[0]?.click();
    const submit = document.querySelector<HTMLButtonElement>('[data-support-submit]');
    submit?.click();
    submit?.click();
    expect(data.approve).toHaveBeenCalledTimes(1);
  });

  it('retries one action with the same key and starts a new key after a key conflict', async () => {
    data.revoke
      .mockRejectedValueOnce(apiFailure({ kind: 'unavailable', status: 503, retryable: true }))
      .mockRejectedValueOnce(
        apiFailure({ kind: 'idempotency_conflict', status: 409, code: 'idempotency_conflict' }),
      )
      .mockResolvedValue(undefined);
    const { harness } = await render();
    await (await harness.revokeButtons())[0]?.click();
    await (await harness.submit()).click();
    await (await harness.submit()).click();
    await (await harness.submit()).click();
    const keys = data.revoke.mock.calls.map(([, intent]) => intent.idempotencyKey);
    expect(keys).toHaveLength(3);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[1]);
  });

  it.each([
    ['approve', 'forbidden', 403, 'approver_not_tenant_admin', 'Only an administrator'],
    ['approve', 'conflict', 409, 'grant_not_requested', 'no longer waiting for approval'],
    ['revoke', 'conflict', 409, 'grant_already_revoked', 'already been revoked'],
    ['approve', 'idempotency_conflict', 409, 'idempotency_conflict', 'earlier attempt'],
    ['approve', 'precondition_failed', 412, 'precondition_failed', 'changed while you were'],
    ['approve', 'validation', 422, 'approver_must_differ', 'cannot approve it'],
    ['approve', 'unavailable', 503, 'service_unavailable', 'temporarily unavailable'],
    ['approve', 'forbidden', 403, 'forbidden', 'The server refused.'],
    ['revoke', 'not_found', 404, 'not_found', 'The server refused.'],
    ['approve', 'rate_limited', 429, 'rate_limited', 'The server refused.'],
  ] as const)(
    'explains a refused %s (%s %i %s) and offers a reload',
    async (action, kind, status, code, message) => {
      data[action].mockRejectedValue(apiFailure({ kind, status, code }));
      const { harness } = await render();
      const open = action === 'approve' ? harness.approveButtons : harness.revokeButtons;
      await (await open())[0]?.click();
      await (await harness.submit()).click();
      const summary = await harness.errorSummary();
      expect(await summary.text()).toContain(message);
      expect(await summary.text()).toContain(code);
      expect(await summary.isFocused()).toBe(true);
      const reads = data.list.mock.calls.length;
      await (await harness.reloadFromDialog()).click();
      expect(data.list.mock.calls.length).toBe(reads + 1);
      expect(await harness.dialog()).not.toBeNull();
    },
  );

  it('keeps the dialog on its record across a reload and closes it once the row is gone', async () => {
    data.approve.mockRejectedValue(
      apiFailure({ kind: 'conflict', status: 409, code: 'grant_not_requested' }),
    );
    const { harness } = await render();
    await (await harness.approveButtons())[0]?.click();
    await (await harness.submit()).click();
    data.list.mockResolvedValue(grantPage([supportGrant({ state: 'revoked' })]));
    await (await harness.reloadFromDialog()).click();
    expect(await harness.stale()).not.toBeNull();
    expect(await (await harness.submit()).getProperty<boolean>('disabled')).toBe(true);
    data.list.mockResolvedValue(grantPage([]));
    await (await harness.reloadFromDialog()).click();
    expect(await harness.dialog()).toBeNull();
  });

  it('keeps the dialog open while the decision is in flight, so a refusal is not lost', async () => {
    let refuse: (error: unknown) => void = () => undefined;
    data.approve.mockReturnValue(new Promise<void>((_resolve, reject) => (refuse = reject)));
    const { harness } = await render();
    await (await harness.approveButtons())[0]?.click();
    const cancel = document.querySelector<HTMLButtonElement>('[data-support-cancel]');
    document.querySelector<HTMLButtonElement>('[data-support-submit]')?.click();
    await harness.dialog();
    expect(cancel?.disabled).toBe(true);
    document
      .querySelector('[data-support-dialog]')
      ?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    expect(await harness.dialog()).not.toBeNull();
    refuse(apiFailure({ kind: 'validation', status: 422, code: 'approver_must_differ' }));
    await vi.waitFor(async () => {
      expect(await (await harness.errorSummary()).text()).toContain('cannot approve it');
    });
  });

  it('warns that the list is stale when the reload after a decision fails', async () => {
    const { harness } = await render();
    await (await harness.approveButtons())[0]?.click();
    data.list.mockRejectedValue(apiFailure({ kind: 'unavailable', status: 503 }));
    await (await harness.submit()).click();
    expect(await harness.refreshFailed()).not.toBeNull();
    expect(await harness.cards()).toHaveLength(1);
  });

  it('disables the decisions and says why without the approval permission', async () => {
    session.granted.set(new Set(['support:read']));
    const { harness } = await render();
    const approve = (await harness.approveButtons())[0];
    expect(await approve?.getProperty<boolean>('disabled')).toBe(true);
    expect(await (await harness.revokeButtons())[0]?.getProperty<boolean>('disabled')).toBe(true);
    expect(await (await harness.permissionReasons())[0]?.text()).toContain('support:approve');
    expect(await approve?.getAttribute('aria-describedby')).toContain('support-reason-grant-1');
    await approve?.click();
    expect(await harness.dialog()).toBeNull();
  });

  it('offers no decision on a narrow viewport and rechecks before sending', async () => {
    const { harness } = await render();
    await (await harness.approveButtons())[0]?.click();
    wide.set(false);
    document.querySelector<HTMLButtonElement>('[data-support-submit]')?.click();
    expect(data.approve).not.toHaveBeenCalled();
    expect(await harness.approveButtons()).toHaveLength(0);
    expect(await harness.content()).toContain('Desktop required');
  });
});
