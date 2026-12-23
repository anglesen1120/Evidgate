import { computed, signal } from '@angular/core';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideRouter } from '@angular/router';
import type { ChecklistItemDto, ManualCaseListItemDto } from '@evidgate/sdk';

import { AuthoringPendingDataService } from '../../../core/data/authoring-pending-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ChecklistReviewTabComponent } from './checklist-review-tab.component';
import { PENDING_COPY } from './pending-changes.copy';
import { CHANGE, ITEM, PROJECT, PendingUiHarness, pendingError } from './pending-changes.testing';

const OTHER = '018f0000-0000-7000-8000-000000000009';

class StructuralHarness extends PendingUiHarness {
  async type(selector: string, value: string) {
    const field = await this.documentRootLocatorFactory().locatorFor(selector)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
  }
  async overlayValue(selector: string) {
    const field = await this.documentRootLocatorFactory().locatorFor(selector)();
    return field.getProperty<string>('value');
  }
}

const item = (id: string, title: string): ChecklistItemDto =>
  ({ item_id: id, title, state: 'active' }) as ChecklistItemDto;

const kase = (id: string, code: string): ManualCaseListItemDto =>
  ({ case_id: id, code, title: code, state: 'draft' }) as ManualCaseListItemDto;

provideLayoutTestStubs();
describe('ChecklistReviewTabComponent merge and split', () => {
  const queue = vi.fn<AuthoringPendingDataService['queue']>();
  const listPending = vi.fn<AuthoringPendingDataService['listPending']>();
  const checklistItems = vi.fn<AuthoringPendingDataService['checklistItems']>();
  const itemCases = vi.fn<AuthoringPendingDataService['itemCases']>();
  let fixture: ComponentFixture<ChecklistReviewTabComponent>;

  beforeEach(() => {
    queue.mockReset().mockResolvedValue({
      change_id: CHANGE,
      state: 'pending',
      base_version: 1,
      created_at: '2026-11-19T00:00:00Z',
    });
    listPending.mockReset().mockResolvedValue({ items: [], next_cursor: null });
    checklistItems.mockReset().mockResolvedValue({
      items: [item(ITEM, 'Pay by card'), item(OTHER, 'Pay with a card')],
      next_cursor: null,
    });
    itemCases.mockReset().mockResolvedValue({ items: [], next_cursor: null });
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: SessionStore,
          useValue: { currentProject: signal({ id: PROJECT, org_id: 'org' }), has: () => true },
        },
        {
          provide: NarrowMutationPolicy,
          useValue: {
            canMutate: signal(true),
            narrow: computed(() => false),
            allowsMutation: () => true,
          },
        },
        {
          provide: AuthoringPendingDataService,
          useValue: { queue, listPending, checklistItems, itemCases },
        },
      ],
    });
  });

  async function open(kind: 'merge' | 'split') {
    fixture = TestBed.createComponent(ChecklistReviewTabComponent);
    fixture.componentRef.setInput('projectId', PROJECT);
    fixture.componentRef.setInput('itemId', ITEM);
    fixture.detectChanges();
    await fixture.whenStable();
    const ui = await TestbedHarnessEnvironment.harnessForFixture(fixture, StructuralHarness);
    await ui.click(`[data-review-${kind}]`);
    await fixture.whenStable();
    return ui;
  }

  it('queues a merge only once a second item is chosen, on the chosen survivor', async () => {
    const ui = await open('merge');
    await ui.overlayClick('[data-queue-submit]');
    expect(queue).not.toHaveBeenCalled();
    expect(await ui.overlayCount('#queue-errors')).toBe(1);

    await ui.overlayClick('#merge-item-1');
    await ui.overlayClick(`[data-merge-survivor] input[value="${OTHER}"]`);
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    expect(queue.mock.calls[0]?.[1]).toEqual({
      target_kind: 'checklist_item',
      target_id: OTHER,
      change_type: 'merge',
      payload: { source_item_ids: [ITEM, OTHER], survivor_item_id: OTHER },
    });
    expect(await ui.overlayCount('[data-queue-dialog]')).toBe(0);
  });

  it('queues a split with two titles and the typed reason, and refuses a blank title', async () => {
    const ui = await open('split');
    await ui.type('#split-title-0', 'Pay by card');
    await ui.overlayClick('[data-queue-submit]');
    expect(queue).not.toHaveBeenCalled();

    await ui.type('#split-title-1', 'Pay by wallet');
    await ui.type('#queue-reason', 'Two behaviours');
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    expect(queue.mock.calls[0]?.[1]).toEqual({
      target_kind: 'checklist_item',
      target_id: ITEM,
      change_type: 'split',
      payload: { new_items: [{ title: 'Pay by card' }, { title: 'Pay by wallet' }] },
      reason: 'Two behaviours',
    });
  });

  it('moves the chosen case to the second new item and leaves the others unassigned', async () => {
    itemCases.mockResolvedValue({
      items: [kase('case-1', 'SHOP-1'), kase('case-2', 'SHOP-2')],
      next_cursor: null,
    });
    const ui = await open('split');
    await ui.type('#split-title-0', 'Pay by card');
    await ui.type('#split-title-1', 'Pay by wallet');
    await ui.overlayClick('#split-case-case-2');
    await fixture.whenStable();
    [...document.querySelectorAll<HTMLElement>('[role="option"]')].at(1)?.click();
    await fixture.whenStable();
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    expect(queue.mock.calls[0]?.[1].payload).toMatchObject({
      case_assignments: [{ case_id: 'case-2', item_index: 1 }],
    });
  });

  it('keeps everything typed when the server refuses to queue the split', async () => {
    queue.mockRejectedValue(
      new ApiRequestError({
        ...pendingError('conflict', 409),
        details: [{ path: '/target_id', reason: 'change_already_pending' }],
      }),
    );
    const ui = await open('split');
    await ui.type('#split-title-0', 'Pay by card');
    await ui.type('#split-title-1', 'Pay by wallet');
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    const refusal = await ui.overlayText('[data-queue-refusal]');
    expect(refusal).toContain(PENDING_COPY.queueFailed);
    expect(refusal).toContain(PENDING_COPY.duplicatePending);
    expect(refusal).not.toContain('change_already_pending');
    expect(await ui.overlayValue('#split-title-1')).toBe('Pay by wallet');
  });

  it('brings a server refusal into view and gives it focus', async () => {
    queue.mockRejectedValue(new ApiRequestError(pendingError('conflict', 409)));
    const ui = await open('split');
    await ui.type('#split-title-0', 'Pay by card');
    await ui.type('#split-title-1', 'Pay by wallet');
    const scrolled = vi.spyOn(Element.prototype, 'scrollIntoView');
    scrolled.mockClear();
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    const box = document.querySelector('[data-queue-refusal]');
    expect(document.activeElement).toBe(box);
    expect(scrolled.mock.contexts).toContain(box);
    expect(scrolled).toHaveBeenLastCalledWith({ block: 'center' });
  });

  it('says each refused reason in words, and keeps only an unknown code', async () => {
    queue.mockRejectedValue(
      new ApiRequestError({
        ...pendingError('validation', 422),
        details: [
          { path: '/payload/new_items/0/title', reason: 'payload_invalid' },
          { path: '/payload/new_items/1/title', reason: 'payload_invalid' },
          { path: '/payload', reason: 'brand_new_code' },
        ],
      }),
    );
    const ui = await open('split');
    await ui.type('#split-title-0', 'Pay by card');
    await ui.type('#split-title-1', 'Pay by wallet');
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    const refusal = await ui.overlayText('[data-queue-refusal]');
    expect(refusal.match(/A value in this change is not accepted/g)).toHaveLength(1);
    expect(refusal).toContain('The server refused this change: brand_new_code.');
    expect(refusal).not.toContain('payload_invalid');
    expect(refusal).not.toContain('/payload');
  });

  it('shows the pending limit without the detail code behind it', async () => {
    queue.mockRejectedValue(
      new ApiRequestError({
        ...pendingError('rate_limited', 429),
        code: 'quota_exceeded',
        details: [{ path: '/pending', reason: 'reached' }],
      }),
    );
    const ui = await open('split');
    await ui.type('#split-title-0', 'Pay by card');
    await ui.type('#split-title-1', 'Pay by wallet');
    await ui.overlayClick('[data-queue-submit]');
    await fixture.whenStable();
    expect((await ui.overlayText('[data-queue-refusal]')).trim()).toBe(PENDING_COPY.quotaExceeded);
  });

  it('names the current item instead of its id while the loaded items do not hold it', async () => {
    checklistItems.mockResolvedValue({
      items: [item(OTHER, 'Pay with a card')],
      next_cursor: 'more',
    });
    await open('merge');
    const label = document.querySelector('label[for="merge-item-0"] bdi');
    expect(label?.textContent).toBe('Item under review');
    const survivor = document.querySelector('[data-merge-survivor] bdi');
    expect(survivor?.textContent).toBe('Item under review');
  });

  it.each(['merge', 'split'] as const)(
    "puts the tab's own reason back when an edited %s dialog is cancelled",
    async (kind) => {
      const ui = await open(kind);
      await ui.overlayClick('[data-queue-cancel]');
      await fixture.whenStable();
      await ui.type('#review-reason', 'Typed on the form');
      await ui.click(`[data-review-${kind}]`);
      await fixture.whenStable();
      expect(await ui.overlayValue('#queue-reason')).toBe('Typed on the form');
      await ui.type('#queue-reason', 'Typed in the dialog');
      await ui.overlayClick('[data-queue-cancel]');
      await fixture.whenStable();
      expect(await ui.overlayValue('#review-reason')).toBe('Typed on the form');
    },
  );

  it.each(['merge', 'split'] as const)(
    'drops the reason of an abandoned %s when its dialog is cancelled',
    async (kind) => {
      const ui = await open(kind);
      await ui.type('#queue-reason', 'Not after all');
      await ui.overlayClick('[data-queue-cancel]');
      await fixture.whenStable();
      expect(await ui.overlayValue('#review-reason')).toBe('');
      await ui.click(`[data-review-${kind}]`);
      await fixture.whenStable();
      expect(await ui.overlayValue('#queue-reason')).toBe('');
    },
  );
});
