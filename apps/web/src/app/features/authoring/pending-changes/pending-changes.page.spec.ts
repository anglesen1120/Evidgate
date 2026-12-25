import { ComponentHarness, manualChangeDetection } from '@angular/cdk/testing';
import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import type { AuthoringChangePageResponse } from '@evidgate/sdk';
import { readFileSync } from 'node:fs';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import {
  AuthoringPendingDataService,
  type AuthoringPendingSelection,
} from '../../../core/data/authoring-pending-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { PendingChangesPage } from './pending-changes.page';
import { PendingChangesStore } from './pending-changes.store';
import { PENDING_COPY } from './pending-changes.copy';
import { PENDING_UI } from './pending-changes.ui-copy';
import { AuthoringVersionsDataService } from '../../../core/data/authoring-versions-data.service';
import {
  CHANGE,
  ITEM,
  PROJECT,
  PendingConsentHarness,
  PendingUiHarness,
  pendingError,
  pendingRow,
} from './pending-changes.testing';

class PreviewHarness extends ComponentHarness {
  static hostSelector = 'button[data-pending-preview]';
  readonly icon = this.locatorFor('hlm-icon');
  async button() {
    return this.host();
  }
}

provideLayoutTestStubs();
describe('PendingChangesPage', () => {
  const writable = signal(true);
  const desktop = signal(true);
  const listPending = vi.fn<AuthoringPendingDataService['listPending']>();
  const selection = vi.fn<AuthoringPendingDataService['selection']>();
  const apply = vi.fn<AuthoringPendingDataService['apply']>();
  const discard = vi.fn<AuthoringPendingDataService['discard']>();
  beforeEach(() => {
    writable.set(true);
    desktop.set(true);
    listPending.mockReset().mockResolvedValue({ items: [pendingRow()], next_cursor: null });
    selection.mockReset().mockResolvedValue({ items: [pendingRow()], batchEtag: '"batch"' });
    apply.mockReset().mockResolvedValue({
      batch_id: CHANGE,
      applied_change_ids: [CHANGE],
      versions: [],
      lineage: [],
      committed_at: '2026-11-19T00:00:00Z',
    });
    discard.mockReset().mockResolvedValue({
      change_id: CHANGE,
      state: 'discarded',
      discarded_at: '2026-11-19T00:00:00Z',
    });
    TestBed.configureTestingModule({
      imports: [PendingChangesPage],
      providers: [
        provideRouter([]),
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { data: { pageHeadingLevel: 1 } },
            data: of({ pageHeadingLevel: 1 }),
          },
        },
        {
          provide: SessionStore,
          useValue: {
            currentProject: signal({ id: PROJECT }),
            has: (code: string) => code.endsWith(':read') || writable(),
          },
        },
        {
          provide: NarrowMutationPolicy,
          useValue: {
            canMutate: desktop,
            narrow: computed(() => !desktop()),
            allowsMutation: () => desktop(),
          },
        },
        {
          provide: AuthoringPendingDataService,
          useValue: {
            listPending,
            selection,
            apply,
            discard,
            checklistItems: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
          },
        },
        {
          provide: AuthoringVersionsDataService,
          useValue: { recent: vi.fn().mockResolvedValue({ items: [], next_cursor: null }) },
        },
      ],
    });
  });
  async function setup() {
    const fixture = TestBed.createComponent(PendingChangesPage);
    fixture.detectChanges();
    await fixture.whenStable();
    return {
      fixture,
      store: fixture.debugElement.injector.get(PendingChangesStore),
      ui: await TestbedHarnessEnvironment.harnessForFixture(fixture, PendingUiHarness),
      root: TestbedHarnessEnvironment.documentRootLoader(fixture),
    };
  }
  it('uses the shared cursor pager, replaces rows and keeps Previous available on an empty last page', async () => {
    const row = pendingRow();
    const nextRow = { ...row, change_id: ITEM };
    listPending.mockResolvedValueOnce({ items: [row], next_cursor: 'c2' });
    const { ui, store } = await setup();
    expect(await ui.count('app-data-table-pager')).toBe(1);
    expect(await ui.text()).toContain('Oldest first (server order)');
    expect(await ui.text()).toContain('Server filter: pending changes.');
    expect(await ui.textAt('app-data-table-pager [role="status"]')).toBe('Page 1');
    listPending.mockResolvedValueOnce({ items: [nextRow], next_cursor: 'c3' });
    await ui.click('app-data-table-pager [data-page="next"]');
    expect(store.rows()).toEqual([nextRow]);
    expect(await ui.textAt('app-data-table-pager [role="status"]')).toBe('Page 2');
    listPending.mockResolvedValueOnce({ items: [], next_cursor: null });
    await ui.click('app-data-table-pager [data-page="next"]');
    expect(store.rows()).toEqual([]);
    expect(await ui.count('app-data-table-pager')).toBe(1);
    expect(await ui.textAt('app-data-table-pager [role="status"]')).toBe('Page 3');
    listPending.mockResolvedValueOnce({ items: [nextRow], next_cursor: 'c3' });
    await ui.click('app-data-table-pager [data-page="previous"]');
    expect(store.rows()).toEqual([nextRow]);
    expect(store.page()).toBe(2);
  });
  it.each([
    ['rate_limited', 429],
    ['unavailable', 503],
  ] as const)(
    'reloads the accepted queue after discard %s, then permits explicit replay',
    async (kind, status) => {
      discard.mockRejectedValueOnce(
        new ApiRequestError({ ...pendingError(kind, status), retryable: true }),
      );
      const { ui, store, fixture } = await setup();
      await store.discard(CHANGE);
      await fixture.whenStable();
      expect(store.pendingPage()).toBeNull();
      expect(store.rows()).toHaveLength(1);
      await ui.click('app-retry-after button');
      expect(listPending).toHaveBeenCalledTimes(2);
      expect(discard).toHaveBeenCalledTimes(1);
      expect(store.queueStale()).toBe(false);
      expect(await store.discard(CHANGE)).toBe(true);
      expect(discard.mock.calls[1]?.[2]).toBe(discard.mock.calls[0]?.[2]);
      expect(store.rows()).toEqual([]);
    },
  );
  it.each([
    ['rate_limited', 429],
    ['unavailable', 503],
  ] as const)(
    'retries a failed later queue page after %s without restarting at page one',
    async (kind, status) => {
      listPending.mockResolvedValueOnce({ items: [pendingRow()], next_cursor: 'second' });
      const { ui, store, fixture } = await setup();
      listPending.mockRejectedValueOnce(
        new ApiRequestError({ ...pendingError(kind, status), retryable: true }),
      );
      await store.next();
      await fixture.whenStable();
      expect(store.page()).toBe(1);
      expect(store.pendingPage()).toEqual({ page: 2, cursor: 'second' });
      const second = { ...pendingRow(), change_id: ITEM };
      listPending.mockResolvedValueOnce({ items: [second], next_cursor: null });
      await ui.click('app-retry-after button');
      expect(listPending.mock.lastCall?.[2]).toBe('second');
      expect(listPending).toHaveBeenCalledTimes(3);
      expect(store.page()).toBe(2);
      expect(store.rows()).toEqual([second]);
      expect(store.pendingPage()).toBeNull();
      expect(discard).not.toHaveBeenCalled();
    },
  );
  it('renders a confirmed empty queue with Apply disabled and the reason beside it', async () => {
    listPending.mockResolvedValue({ items: [], next_cursor: null });
    const { ui } = await setup();
    expect(await ui.text()).toContain(PENDING_COPY.emptyTitle);
    expect(await ui.disabled('[data-pending-apply]')).toBe(true);
    expect(await ui.text()).toContain(PENDING_UI.applyEmpty);
    expect(apply).not.toHaveBeenCalled();
  });
  it('uses the Vietnamese authoring term for the confirmed empty queue body', async () => {
    listPending.mockResolvedValue({ items: [], next_cursor: null });
    const { ui } = await setup();
    const catalog = new DOMParser().parseFromString(
      readFileSync('src/locale/messages.vi.xlf', 'utf8'),
      'application/xml',
    );
    const unit = catalog.querySelector('trans-unit[id="authoring.pending-changes.empty-body"]');
    expect(unit?.querySelector('source')?.textContent).toBe(PENDING_COPY.emptyBody);
    expect(await ui.text()).toContain(PENDING_COPY.emptyBody);
    expect(unit?.querySelector('target')?.textContent).toBe(
      'Dự án này không có thay đổi biên soạn nào trong hàng chờ.',
    );
  });
  it('renders rows, exact selection, full escaped comment and no row apply', async () => {
    const { fixture, ui } = await setup();
    const action = await TestbedHarnessEnvironment.loader(fixture).getHarness(PreviewHarness);
    const button = await action.button();
    expect(await button.getAttribute('aria-label')).toContain(CHANGE);
    expect(await button.getAttribute('aria-label')).toMatch(/^View /);
    expect(await button.text({ exclude: '[popover]' })).toBe('');
    expect(await (await action.icon()).getAttribute('aria-hidden')).toBe('true');
    expect(await ui.text()).toContain('Review this change');
    await button.click();
    expect(await ui.overlayText('[data-pending-preview-content]')).toContain(
      '<script>plain text</script>',
    );
    expect(await ui.overlayText('[data-pending-preview-content]')).toContain(
      'Long comment. '.repeat(80).trim(),
    );
    expect(await ui.overlayCount('[data-pending-preview-content] script')).toBe(0);
    expect(await ui.count('[data-pending-apply]')).toBe(1);
  });
  it('keeps the loaded count separate from the batch selection when inspecting a change', async () => {
    listPending.mockResolvedValue({ items: [pendingRow()], next_cursor: 'more' });
    const { ui } = await setup();
    await ui.click('[data-pending-select-all] button');
    await ui.click('[data-pending-preview]');
    expect(await ui.textAt('[data-pending-loaded-count]')).toBe('1');
    expect(await ui.textAt('[data-pending-selected-count]')).toBe('0');
    expect(await ui.disabled('[data-pending-apply]')).toBe(true);
  });
  it.each([
    { kind: 'comment', stale: false, state: 'Queued' },
    { kind: 'comment', stale: true, state: 'Stale' },
    { kind: 'merge', stale: false, state: 'Queued' },
  ] as const)(
    'shows $state on the inspected $kind without applying it',
    async ({ kind, stale, state }) => {
      listPending.mockResolvedValue({ items: [{ ...pendingRow(kind), stale }], next_cursor: null });
      const { ui } = await setup();
      await ui.click('[data-pending-preview]');
      expect(await ui.overlayText('[data-pending-preview-state]')).toContain(state);
      expect(apply).not.toHaveBeenCalled();
    },
  );
  it.each(['comment', 'delete', 'merge', 'split'] as const)(
    'shows the %s plain-text preview and supplied lineage',
    async (kind) => {
      listPending.mockResolvedValue({ items: [pendingRow(kind)], next_cursor: null });
      const { ui } = await setup();
      await ui.click('[data-pending-preview]');
      const preview = await ui.overlayText('[data-pending-preview-content]');
      expect(preview).toContain(
        PENDING_COPY[
          kind === 'comment'
            ? 'commentLabel'
            : kind === 'delete'
              ? 'deleteLabel'
              : kind === 'merge'
                ? 'mergeLabel'
                : 'splitLabel'
        ],
      );
      expect(preview).toContain(
        kind === 'split' ? 'New split item' : kind === 'comment' ? 'plain text' : ITEM,
      );
    },
  );
  it('requires explicit confirmation with Cancel focused and shows comment-only receipt zero', async () => {
    const { ui, root, fixture } = await setup();
    await ui.click('[data-pending-apply]');
    const dialog = await root.getHarness(PendingConsentHarness);
    expect(await dialog.cancelFocused()).toBe(true);
    expect(await dialog.text()).toContain(CHANGE);
    expect(apply).not.toHaveBeenCalled();
    await dialog.confirm();
    await fixture.whenStable();
    expect(apply).toHaveBeenCalledTimes(1);
    // The confirmed apply has rendered; one stabilization covers the single receipt read.
    await manualChangeDetection(async () => {
      expect(await ui.textAt('[data-pending-receipt]')).toContain(PENDING_COPY.receiptCommentOnly);
    });
  });
  it('keeps queue and local reason unchanged after 412 until explicit Reload', async () => {
    apply.mockRejectedValue(new ApiRequestError(pendingError('precondition_failed', 412)));
    const { ui, root, store, fixture } = await setup();
    store.setReason('Keep this draft');
    await ui.click('[data-pending-apply]');
    await (await root.getHarness(PendingConsentHarness)).confirm();
    await fixture.whenStable();
    // No events occur in these assertions; the explicit stability wait above already rendered
    // the refusal, including its replacement dialog.
    await manualChangeDetection(async () => {
      expect(store.rows()).toHaveLength(1);
      expect(store.localReason()).toBe('Keep this draft');
      expect(listPending).toHaveBeenCalledTimes(1);
      expect(await root.getAllHarnesses(PendingConsentHarness)).toHaveLength(0);
      expect(store.conflict()).not.toBeNull();
      expect(await ui.count('app-conflict-dialog')).toBe(1);
    });
  });
  it('keeps the readable queue and disables writes after 403 write refusal', async () => {
    apply.mockRejectedValue(new ApiRequestError(pendingError('forbidden', 403)));
    const { ui, root, fixture } = await setup();
    await ui.click('[data-pending-apply]');
    await (await root.getHarness(PendingConsentHarness)).confirm();
    await fixture.whenStable();
    await manualChangeDetection(async () => {
      expect(await ui.text()).toContain(PENDING_COPY.readOnly);
      expect(await ui.text()).toContain('Review this change');
      expect(await ui.disabled('[data-pending-apply]')).toBe(true);
    });
    listPending.mockResolvedValue({ items: [pendingRow()], next_cursor: null });
    await fixture.debugElement.injector.get(PendingChangesStore).reload();
    await fixture.whenStable();
    expect(await ui.disabled('[data-pending-apply]')).toBe(false);
  });
  it.each(['merge', 'split'] as const)(
    'consents to a %s as destructive and shows its lineage in the receipt',
    async (kind) => {
      listPending.mockResolvedValue({ items: [pendingRow(kind)], next_cursor: null });
      selection.mockResolvedValue({ items: [pendingRow(kind)], batchEtag: '"batch"' });
      apply.mockResolvedValue({
        batch_id: CHANGE,
        applied_change_ids: [CHANGE],
        versions: [],
        lineage: [
          {
            from_item_id: ITEM,
            to_item_id: PROJECT,
            relation: kind === 'merge' ? 'merged_into' : 'split_from',
          },
        ],
        committed_at: '2026-11-19T00:00:00Z',
      });
      const { ui, root, fixture } = await setup();
      await ui.click('[data-pending-apply]');
      const consent = await root.getHarness(PendingConsentHarness);
      expect(await consent.destructive()).toBe(true);
      expect(await consent.text()).toContain(
        kind === 'merge' ? PENDING_COPY.mergeConsequence : PENDING_COPY.splitConsequence,
      );
      await consent.confirm();
      await fixture.whenStable();
      await manualChangeDetection(async () => {
        const receipt = await ui.textAt('[data-pending-receipt]');
        expect(receipt).toContain(PENDING_COPY.receiptLineage);
        expect(receipt).toContain(ITEM);
        expect(receipt).toContain(
          kind === 'merge' ? PENDING_COPY.mergeLabel : PENDING_COPY.splitLabel,
        );
      });
    },
  );
  it('removes mutations and consent on narrow resize but retains readable facts', async () => {
    const { ui, root, fixture } = await setup();
    await ui.click('[data-pending-apply]');
    desktop.set(false);
    await fixture.whenStable();
    await manualChangeDetection(async () => {
      expect(await root.getAllHarnesses(PendingConsentHarness)).toHaveLength(0);
      expect(await ui.count('[data-pending-apply]')).toBe(0);
      expect(await ui.text()).toContain('Review this change');
      // The selection only feeds Apply, so both kinds of checkbox lock and say why.
      expect(await ui.disabled('[data-pending-select-all] button')).toBe(true);
      expect(await ui.disabled('app-data-table hlm-checkbox button')).toBe(true);
      expect(await ui.textAt('#pending-select-narrow')).toBe(PENDING_UI.narrowSelection);
      expect(await ui.count('button[aria-describedby~="pending-select-narrow"]')).toBe(2);
      expect(apply).not.toHaveBeenCalled();
    });
  });
  it('uses the forbidden request pattern for read denial', async () => {
    listPending.mockRejectedValue(new ApiRequestError(pendingError('forbidden', 403)));
    const { ui } = await setup();
    expect(await ui.count('app-forbidden-pattern')).toBe(1);
    expect(await ui.count('app-data-table')).toBe(0);
  });
  it('names the delete operation and target in destructive apply consent', async () => {
    listPending.mockResolvedValue({ items: [pendingRow('delete')], next_cursor: null });
    const { ui, root } = await setup();
    await ui.click('[data-pending-apply]');
    const dialog = await root.getHarness(PendingConsentHarness);
    const text = await dialog.text();
    expect(text).toContain(PENDING_COPY.deleteLabel);
    expect(text).toContain(ITEM);
    expect(text).toContain(PENDING_COPY.deleteConsequence);
    expect(await dialog.destructive()).toBe(true);
    expect(await dialog.cancelFocused()).toBe(true);
    expect(apply).not.toHaveBeenCalled();
    await dialog.cancel();
  });
  it.each(['next', 'reload'] as const)(
    'hides cached rows, preview and receipt when %s is forbidden',
    async (method) => {
      listPending.mockResolvedValue({ items: [pendingRow()], next_cursor: 'next' });
      const { ui, store, fixture } = await setup();
      await store.apply();
      await store.reload();
      await ui.click('[data-pending-preview]');
      expect(await ui.overlayCount('[data-pending-preview-content]')).toBe(1);
      expect(await ui.count('[data-pending-receipt]')).toBe(1);
      listPending.mockRejectedValue(new ApiRequestError(pendingError('forbidden', 403)));
      await store[method]();
      await fixture.whenStable();
      expect(await ui.count('app-forbidden-pattern')).toBe(1);
      expect(await ui.count('app-data-table')).toBe(0);
      expect(await ui.overlayCount('[data-pending-preview-content]')).toBe(0);
      expect(await ui.count('[data-pending-receipt]')).toBe(0);
      expect(store.targetTitles()).toEqual({});
    },
  );
  it.each(['next', 'reload'] as const)(
    'keeps the preview, queue and focused control during %s and prevents a competing apply',
    async (method) => {
      listPending.mockResolvedValue({ items: [pendingRow()], next_cursor: 'next' });
      const { ui, store, fixture } = await setup();
      await ui.click('[data-pending-preview]');
      const heading = document.querySelector('[data-pending-view-title]');
      expect(heading).not.toBeNull();
      let finish: (page: AuthoringChangePageResponse) => void = () => {
        throw new Error('Read has not started');
      };
      listPending.mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            finish = resolve;
          }),
      );
      const reading = store[method]();
      fixture.detectChanges();
      expect(store.queueStatus()).toBe('ready');
      expect(store.queueLoading()).toBe(true);
      expect(await ui.count('[data-pending-preview]')).toBe(1);
      expect(await ui.overlayText('[data-pending-preview-content]')).toContain('plain text');
      expect(document.activeElement).toBe(heading);
      await expect(store.apply()).resolves.toBe(false);
      expect(selection).not.toHaveBeenCalled();
      const nextRow = { ...pendingRow(), change_id: ITEM };
      finish({ items: [method === 'next' ? nextRow : pendingRow()], next_cursor: null });
      await reading;
      await fixture.whenStable();
      expect(store.queueLoading()).toBe(false);
      if (method === 'reload') expect(document.activeElement).toBe(heading);
      else {
        expect(await ui.overlayCount('[data-pending-preview-content]')).toBe(0);
        expect(store.rows()).toEqual([nextRow]);
        selection.mockResolvedValueOnce({ items: [nextRow], batchEtag: '"next-batch"' });
      }
      await expect(store.apply()).resolves.toBe(true);
    },
  );
  it('does not cancel an apply selection read when Reload is requested', async () => {
    const { store } = await setup();
    let finish: (page: AuthoringPendingSelection) => void = () => {
      throw new Error('Selection has not started');
    };
    selection.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          finish = resolve;
        }),
    );
    const applying = store.apply();
    await store.reload();
    expect(listPending).toHaveBeenCalledTimes(1);
    expect(selection.mock.calls[0]?.[2]?.aborted).toBe(false);
    finish({ items: [pendingRow()], batchEtag: '"batch"' });
    await expect(applying).resolves.toBe(true);
    expect(store.queueStatus()).toBe('ready');
    expect(store.queueLoading()).toBe(false);
  });
  it('uses the quota error code without requiring a details reason', async () => {
    const { store } = await setup();
    apply.mockRejectedValue(
      new ApiRequestError({
        ...pendingError('rate_limited', 429),
        code: 'quota_exceeded',
        details: [],
      }),
    );
    await store.apply();
    expect(store.applyError()?.message).toBe(PENDING_COPY.quotaExceeded);
  });
});
