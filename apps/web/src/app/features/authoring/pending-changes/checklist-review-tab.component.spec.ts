import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideRouter } from '@angular/router';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { AuthoringPendingDataService } from '../../../core/data/authoring-pending-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ChecklistReviewTabComponent } from './checklist-review-tab.component';
import { PENDING_COPY } from './pending-changes.copy';
import { PENDING_UI } from './pending-changes.ui-copy';
import {
  CHANGE,
  ITEM,
  PROJECT,
  PendingConsentHarness,
  PendingUiHarness,
  pendingError,
  pendingRow,
} from './pending-changes.testing';

class ReviewTabHarness extends PendingUiHarness {
  override async set(selector: string, value: string) {
    const field = await this.locatorFor(selector)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
  }
  async value(selector: string) {
    return (await this.locatorFor(selector)()).getProperty<string>('value');
  }
  async attribute(selector: string, name: string) {
    return (await this.locatorFor(selector)()).getAttribute(name);
  }
  async blur(selector: string) {
    await (await this.locatorFor(selector)()).blur();
  }
  async focus(selector: string) {
    await (await this.locatorFor(selector)()).focus();
  }
  async inspectionFocused() {
    return (await this.locatorFor('section[tabindex="-1"]')()).isFocused();
  }
}

provideLayoutTestStubs();
describe('ChecklistReviewTabComponent', () => {
  const queue = vi.fn<AuthoringPendingDataService['queue']>();
  const desktop = signal(true);
  const listPending = vi.fn<AuthoringPendingDataService['listPending']>();
  beforeEach(() => {
    desktop.set(true);
    queue.mockReset().mockResolvedValue({
      change_id: CHANGE,
      state: 'pending',
      base_version: 1,
      created_at: '2026-11-19T00:00:00Z',
    });
    listPending.mockReset().mockResolvedValue({ items: [pendingRow()], next_cursor: null });
    TestBed.configureTestingModule({
      imports: [ChecklistReviewTabComponent],
      providers: [
        provideRouter([]),
        {
          provide: SessionStore,
          useValue: { currentProject: signal({ id: PROJECT, org_id: 'org' }), has: () => true },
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
            queue,
            listPending,
            itemCases: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
          },
        },
      ],
    });
  });
  async function setup(itemId = ITEM) {
    const fixture = TestBed.createComponent(ChecklistReviewTabComponent);
    fixture.componentRef.setInput('projectId', PROJECT);
    fixture.componentRef.setInput('itemId', itemId);
    fixture.detectChanges();
    await fixture.whenStable();
    return {
      fixture,
      ui: await TestbedHarnessEnvironment.harnessForFixture(fixture, ReviewTabHarness),
      root: TestbedHarnessEnvironment.documentRootLoader(fixture),
    };
  }
  it('reads only this item’s queued changes and links the project queue', async () => {
    const { ui } = await setup();
    expect(listPending).toHaveBeenCalledWith(PROJECT, expect.any(AbortSignal), undefined, ITEM, 20);
    expect(await ui.count('[data-review-change]')).toBe(1);
    expect(await ui.text()).toContain(PENDING_UI.openQueue);
  });
  it('renders only this item’s rows when the server ignores the target filter', async () => {
    listPending.mockResolvedValue({
      items: [
        { ...pendingRow(), payload: { body: 'This item’s queued comment' } },
        {
          ...pendingRow(),
          change_id: '018f0000-0000-7000-8000-000000000004',
          target_id: '018f0000-0000-7000-8000-000000000005',
          payload: { body: 'Another item’s queued comment' },
        },
      ],
      next_cursor: null,
    });
    const { ui } = await setup();
    expect(await ui.count('[data-review-change]')).toBe(1);
    await ui.click('[data-review-change]');
    const detail = await ui.overlayText('[data-pending-preview-content]');
    expect(detail).toContain('This item’s queued comment');
    expect(detail).not.toContain('Another item’s queued comment');
  });
  it('renders no rows for an empty item identifier', async () => {
    listPending.mockResolvedValue({
      items: [
        pendingRow(),
        {
          ...pendingRow(),
          change_id: '018f0000-0000-7000-8000-000000000004',
          target_id: '',
        },
      ],
      next_cursor: null,
    });
    const { ui } = await setup('');
    expect(await ui.count('[data-review-change]')).toBe(0);
    expect(await ui.text()).toContain(PENDING_UI.itemEmpty);
    expect(listPending).not.toHaveBeenCalled();
  });
  it('queues a comment through the store and retains the optional reason', async () => {
    const { ui, fixture } = await setup();
    await ui.set('#review-comment', 'A reviewed comment');
    await ui.set('#review-reason', 'Explain the edit');
    await ui.click('[data-review-comment]');
    await fixture.whenStable();
    expect(queue).toHaveBeenCalledWith(
      PROJECT,
      expect.objectContaining({
        change_type: 'comment',
        payload: { body: 'A reviewed comment' },
        reason: 'Explain the edit',
      }),
      expect.any(String),
      expect.any(AbortSignal),
    );
    expect(await ui.value('#review-comment')).toBe('');
    expect(await ui.value('#review-reason')).toBe('Explain the edit');
    expect(await ui.text()).toContain(PENDING_UI.queued);
  });
  it('refuses a blank comment without issuing a queue request', async () => {
    const { ui } = await setup();
    await ui.click('[data-review-comment]');
    expect(queue).not.toHaveBeenCalled();
    expect(await ui.text()).toContain(PENDING_UI.commentRequired);
  });
  it('requires delete confirmation with initial Cancel focus', async () => {
    const { ui, root, fixture } = await setup();
    await ui.click('[data-review-delete]');
    const dialog = await root.getHarness(PendingConsentHarness);
    expect(await dialog.cancelFocused()).toBe(true);
    expect(queue).not.toHaveBeenCalled();
    await dialog.confirm();
    await fixture.whenStable();
    expect(queue).toHaveBeenCalledWith(
      PROJECT,
      expect.objectContaining({ change_type: 'delete', target_id: ITEM }),
      expect.any(String),
      expect.any(AbortSignal),
    );
  });
  it.each([
    ['conflict', 409],
    ['validation', 422],
    ['rate_limited', 429],
  ] as const)('retains the comment and displays a %s refusal', async (kind, status) => {
    queue.mockRejectedValue(
      new ApiRequestError({
        ...pendingError(kind, status),
        details: [
          {
            reason: kind === 'conflict' ? 'change_already_pending' : 'reason_required',
            path: kind === 'conflict' ? '/target_id' : '/reason',
          },
        ],
      }),
    );
    const { ui, fixture } = await setup();
    await ui.set('#review-comment', 'Keep this comment');
    await ui.set('#review-reason', 'Retain the reason');
    await ui.click('[data-review-comment]');
    await fixture.whenStable();
    expect(queue).toHaveBeenCalledTimes(1);
    expect(await ui.value('#review-comment')).toBe('Keep this comment');
    expect(await ui.value('#review-reason')).toBe('Retain the reason');
    expect(await ui.textAt('[data-review-enqueue-error]')).toContain(PENDING_COPY.queueFailed);
    expect(await ui.textAt('[data-review-enqueue-reason]')).toBe(
      kind === 'conflict' ? PENDING_COPY.duplicatePending : PENDING_UI.reasonRejected,
    );
    expect(await ui.text()).not.toContain('reason_required');
    expect(await ui.text()).not.toContain('change_already_pending');
    expect(await ui.count('[data-review-success]')).toBe(0);
  });
  it('projects selectable drafts when resizing narrow and restores them on desktop', async () => {
    const { ui, fixture } = await setup();
    const comment = '<script>unsubmitted</script>\n' + 'Long comment. '.repeat(100);
    const reason = 'Retain this optional reason\nwith its second line';
    await ui.set('#review-comment', comment);
    await ui.set('#review-reason', reason);
    await ui.focus('#review-reason');
    desktop.set(false);
    await fixture.whenStable();
    expect(await ui.count('[data-review-comment]')).toBe(0);
    expect(await ui.count('[data-review-delete]')).toBe(0);
    expect(await ui.textAt('[data-review-comment-snapshot] dt')).toBe(PENDING_COPY.commentLabel);
    expect(await ui.textAt('[data-review-comment-snapshot] dd')).toBe(comment.trim());
    expect(await ui.textAt('[data-review-reason-snapshot] dt')).toBe(PENDING_UI.queueReason);
    expect(await ui.textAt('[data-review-reason-snapshot] dd')).toBe(reason.trim());
    expect(await ui.count('[data-review-comment-snapshot] script')).toBe(0);
    expect(await ui.inspectionFocused()).toBe(true);
    desktop.set(true);
    await fixture.whenStable();
    expect(await ui.value('#review-comment')).toBe(comment);
    expect(await ui.value('#review-reason')).toBe(reason);
    expect(await ui.count('[data-review-comment-snapshot]')).toBe(0);
    expect(queue).not.toHaveBeenCalled();
  });
  it('labels unset drafts in the narrow snapshot', async () => {
    desktop.set(false);
    const { ui } = await setup();
    expect(await ui.textAt('[data-review-comment-snapshot] dd')).toBe(PENDING_COPY.reasonUnset);
    expect(await ui.textAt('[data-review-reason-snapshot] dd')).toBe(PENDING_COPY.reasonUnset);
  });
  it.each([
    ['comment', 2000],
    ['reason', 500],
  ] as const)(
    'validates the %s limit and accepts its exact Unicode boundary',
    async (name, limit) => {
      const { ui, fixture } = await setup();
      const selector = `#review-${name}`;
      expect(await ui.attribute(selector, 'maxlength')).toBeNull();
      expect(await ui.attribute(selector, 'aria-describedby')).toContain(`review-${name}-count`);
      await ui.set('#review-comment', 'A valid comment');
      await ui.set(selector, 'x'.repeat(limit + 1));
      await ui.focus(selector);
      await ui.blur(selector);
      expect(await ui.attribute(selector, 'aria-invalid')).toBe('true');
      expect(await ui.textAt(`#review-${name}-error`)).toContain(limit === 2000 ? '2,000' : '500');
      await ui.click('[data-review-comment]');
      expect(queue).not.toHaveBeenCalled();
      expect(await ui.value(selector)).toBe('x'.repeat(limit + 1));
      const boundary = 'x'.repeat(limit - 1) + '😀';
      await ui.set(selector, boundary);
      expect(await ui.attribute(selector, 'aria-invalid')).toBeNull();
      const formattedLimit = limit === 2000 ? '2,000' : '500';
      expect((await ui.textAt(`#review-${name}-count`)).replace(/\s+/g, ' ')).toBe(
        `${formattedLimit} of ${formattedLimit} characters`,
      );
      await ui.click('[data-review-comment]');
      await fixture.whenStable();
      expect(queue).toHaveBeenCalledTimes(1);
      expect(queue).toHaveBeenCalledWith(
        PROJECT,
        expect.objectContaining(
          name === 'comment' ? { payload: { body: boundary } } : { reason: boundary },
        ),
        expect.any(String),
        expect.any(AbortSignal),
      );
    },
  );
  it.each([
    ['comment', 2000],
    ['reason', 500],
  ] as const)(
    'keeps over-limit %s text intact instead of letting a native UTF-16 cap truncate it',
    async (name, limit) => {
      const { ui } = await setup();
      const selector = `#review-${name}`;
      const over = '😀'.repeat(limit + 1);
      expect(await ui.attribute(selector, 'maxlength')).toBeNull();
      await ui.set(selector, over);
      expect(await ui.value(selector)).toBe(over);
      const formatted = new Intl.NumberFormat('en-US').format(limit + 1);
      expect((await ui.textAt(`#review-${name}-count`)).replace(/\s+/g, ' ')).toContain(
        `${formatted} of`,
      );
      await ui.focus(selector);
      await ui.blur(selector);
      expect(await ui.attribute(selector, 'aria-invalid')).toBe('true');
      await ui.click('[data-review-comment]');
      expect(queue).not.toHaveBeenCalled();
    },
  );
  it('refuses delete consent for an over-limit reason and accepts its corrected boundary', async () => {
    const { ui, root, fixture } = await setup();
    await ui.set('#review-reason', 'r'.repeat(501));
    await ui.click('[data-review-delete]');
    expect(await root.getAllHarnesses(PendingConsentHarness)).toHaveLength(0);
    expect(queue).not.toHaveBeenCalled();
    expect(await ui.attribute('#review-reason', 'aria-invalid')).toBe('true');
    await ui.set('#review-reason', 'r'.repeat(500));
    await ui.click('[data-review-delete]');
    await (await root.getHarness(PendingConsentHarness)).confirm();
    await fixture.whenStable();
    expect(queue).toHaveBeenCalledWith(
      PROJECT,
      expect.objectContaining({ change_type: 'delete', reason: 'r'.repeat(500) }),
      expect.any(String),
      expect.any(AbortSignal),
    );
  });
  it('keeps focus in the split dialog when a new item is removed', async () => {
    const { ui, fixture } = await setup();
    await ui.click('[data-review-split]');
    await fixture.whenStable();
    const priority = document.querySelector('[id="split-priority-0"]');
    expect(priority?.textContent?.trim()).toBe('Not set');
    await ui.overlayClick('[data-split-add]');
    const remove = [...document.querySelectorAll<HTMLButtonElement>('[data-split-remove]')].at(-1);
    remove?.focus();
    remove?.click();
    await fixture.whenStable();
    expect(document.querySelectorAll('[data-split-item]')).toHaveLength(2);
    expect(document.activeElement?.id).toBe('split-title-1');
  });
  it('hides queue controls below the desktop breakpoint', async () => {
    desktop.set(false);
    const { ui } = await setup();
    expect(await ui.count('[data-review-comment]')).toBe(0);
    expect(await ui.count('[data-review-delete]')).toBe(0);
    expect(await ui.count('[data-review-change]')).toBe(1);
  });
});
