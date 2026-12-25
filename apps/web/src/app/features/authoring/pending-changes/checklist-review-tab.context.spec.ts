import { registerLocaleData } from '@angular/common';
import localeVi from '@angular/common/locales/vi';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { LOCALE_ID, computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { clearTranslations, loadTranslations } from '@angular/localize';
import { provideRouter } from '@angular/router';
import type { AuthoringChangeListItem } from '@evidgate/sdk';
import axe from 'axe-core';
import exceptionsDocument from '../../../../../e2e/a11y-exceptions.json';
import {
  AXE_JSDOM_RUN_OPTIONS,
  formatViolations,
  unexceptedViolations,
  type A11yException,
} from '../../../../../e2e/a11y/axe-config';
import { AuthoringPendingDataService } from '../../../core/data/authoring-pending-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ChecklistReviewTabComponent } from './checklist-review-tab.component';
import { CHANGE, ITEM, PROJECT, PendingUiHarness, pendingRow } from './pending-changes.testing';

const A11Y_EXCEPTIONS: readonly A11yException[] = exceptionsDocument.exceptions;

registerLocaleData(localeVi);
provideLayoutTestStubs();

const AUTHOR = '018f0000-0000-7000-8000-000000000044';
const ROW: AuthoringChangeListItem = {
  ...pendingRow(),
  author_membership_id: AUTHOR,
  base_version: 7,
  created_at: '2026-11-19T12:34:56Z',
  reason: 'Retain the server-supplied reason',
  payload: { body: 'A server-supplied comment' },
};
// A row whose provenance enums carry a value this build does not know.
type UnlistedEnumRow = Omit<AuthoringChangeListItem, 'source' | 'state'> &
  Record<'source' | 'state', string>;
const VI = {
  'shared.field-hint.name': 'Gợi ý: {$label}',
  'authoring.review-context.parent-item': 'Mục danh sách kiểm tra cha',
  'authoring.review-context.parent-item-label': 'Mục danh sách kiểm tra cha',
  'authoring.review-context.priority': 'Độ ưu tiên của mục cha',
  'authoring.review-context.related-cases': 'Ca kiểm thử liên quan',
  'authoring.review-context.not-provided': 'Chưa được cung cấp',
  'authoring.review-context.author-id': 'Mã thành viên tác giả',
  'authoring.review-context.author-name': 'Tên hiển thị của tác giả',
  'authoring.review-context.source': 'Nguồn',
  'authoring.review-context.state': 'Trạng thái thay đổi',
  'authoring.review-context.applied': 'Đã áp dụng',
  'authoring.review-context.discarded': 'Đã loại bỏ',
  'authoring.review-context.reason': 'Lý do thay đổi',
  'authoring.pending-changes.change-id': 'Mã thay đổi',
  'authoring.pending-changes.comment-label': 'Bình luận',
  'authoring.pending-changes.manual-source': 'Thủ công',
  'authoring.pending-changes.ai-source': 'AI',
  'authoring.pending-changes.import-source': 'Nhập',
  'authoring.pending-changes.pending-state': 'Đang chờ',
  'authoring.pending-changes.base-version': 'Phiên bản gốc của mục đích',
  'authoring.pending-changes.queued-at': 'Xếp hàng lúc (UTC)',
  'authoring.pending-changes.reason-unset': 'Chưa đặt',
};

class ReviewContextHarness extends PendingUiHarness {
  async fact(scope: 'context' | 'fact', key: string) {
    const selector = `[data-review-${scope}="${key}"]`;
    return scope === 'fact' ? this.overlayText(selector) : this.textAt(selector);
  }
  async value(scope: 'context' | 'fact', key: string) {
    const selector = `[data-review-${scope}="${key}"] dd`;
    return scope === 'fact' ? this.overlayText(selector) : this.textAt(selector);
  }
  async timestamp() {
    return (
      await this.documentRootLocatorFactory().locatorFor('[data-review-fact="created-at"] time')()
    ).getAttribute('datetime');
  }
}

describe.each(['en', 'vi'] as const)('Checklist review context in %s', (locale) => {
  const desktop = signal(true);
  const readable = signal(true);
  const listPending = vi.fn<AuthoringPendingDataService['listPending']>();
  const queue = vi.fn<AuthoringPendingDataService['queue']>();
  const itemCases = vi.fn();
  let previousTheme: string | null;
  let previousLang: string | null;

  beforeEach(() => {
    clearTranslations();
    if (locale === 'vi') loadTranslations(VI);
    previousTheme = document.documentElement.getAttribute('data-theme');
    previousLang = document.documentElement.getAttribute('lang');
    document.documentElement.setAttribute('lang', locale);
    desktop.set(true);
    readable.set(true);
    listPending.mockReset().mockResolvedValue({ items: [ROW], next_cursor: null });
    queue.mockReset();
    itemCases.mockReset().mockResolvedValue({
      items: [
        { case_id: 'case-live', code: 'TC-1', title: 'Live case', state: 'draft' },
        { case_id: 'case-retired', code: 'TC-2', title: 'Retired case', state: 'retired' },
      ],
      next_cursor: null,
    });
    TestBed.configureTestingModule({
      imports: [ChecklistReviewTabComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: LOCALE_ID, useValue: locale },
        {
          provide: SessionStore,
          useValue: {
            currentProject: signal({ id: PROJECT, org_id: 'org' }),
            has: () => readable(),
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
        { provide: AuthoringPendingDataService, useValue: { listPending, queue, itemCases } },
      ],
    });
  });

  afterEach(() => {
    TestBed.resetTestingModule();
    clearTranslations();
    if (previousTheme === null) document.documentElement.removeAttribute('data-theme');
    else document.documentElement.setAttribute('data-theme', previousTheme);
    if (previousLang === null) document.documentElement.removeAttribute('lang');
    else document.documentElement.setAttribute('lang', previousLang);
  });

  async function mount(row: AuthoringChangeListItem | UnlistedEnumRow = ROW) {
    listPending.mockResolvedValue({
      items: [row as AuthoringChangeListItem],
      next_cursor: null,
    });
    const fixture = TestBed.createComponent(ChecklistReviewTabComponent);
    fixture.componentRef.setInput('projectId', PROJECT);
    fixture.componentRef.setInput('itemId', ITEM);
    await fixture.whenStable();
    return {
      fixture,
      ui: await TestbedHarnessEnvironment.harnessForFixture(fixture, ReviewContextHarness),
    };
  }
  async function mountView(row: AuthoringChangeListItem | UnlistedEnumRow = ROW) {
    const mounted = await mount(row);
    await mounted.ui.click('[data-review-change]');
    return mounted;
  }

  it('renders the labelled parent checklist item identifier with the shared copy primitive', async () => {
    const { ui } = await mount();
    expect(await ui.fact('context', 'parent-item')).toContain(
      locale === 'vi' ? VI['authoring.review-context.parent-item'] : 'Parent checklist item',
    );
    expect(await ui.value('context', 'parent-item')).toContain(ITEM);
    expect(await ui.count('[data-review-context="parent-item"] app-copyable-identifier')).toBe(1);
  });

  it('gives comment guidance a localized, initially collapsed disclosure', async () => {
    const { ui } = await mount();
    const name = locale === 'vi' ? 'Gợi ý: Bình luận' : 'Hint: Comment';
    expect(
      await ui.count(
        `button[aria-controls="review-comment-hint"][aria-label="${name}"][aria-expanded="false"]`,
      ),
    ).toBe(1);
  });

  it('marks parent priority as Not provided instead of borrowing the case priority', async () => {
    const { ui } = await mount();
    expect(await ui.value('context', 'priority')).toBe(
      locale === 'vi' ? VI['authoring.review-context.not-provided'] : 'Not provided',
    );
  });

  it('links the live cases of this item and leaves retired ones out', async () => {
    const { ui } = await mount();
    expect(itemCases).toHaveBeenCalledWith(PROJECT, ITEM, expect.any(AbortSignal));
    expect(await ui.count('[data-review-context="related-cases"] a')).toBe(1);
    const linked = await ui.textAt('[data-review-context="related-cases"] a');
    expect(linked).toBe('TC-1 · Live case');
  });

  it('says the related cases could not be read instead of showing none', async () => {
    itemCases.mockRejectedValue(new Error('unavailable'));
    const { ui } = await mount();
    expect(await ui.value('context', 'related-cases')).toBe('Related cases could not be loaded.');
  });

  it('does not claim there are no live cases while later pages are unread', async () => {
    itemCases.mockResolvedValue({
      items: [{ case_id: 'case-retired', code: 'TC-2', title: 'Retired case', state: 'retired' }],
      next_cursor: 'later',
    });
    const { ui } = await mount();
    expect(await ui.value('context', 'related-cases')).toBe(
      'This item has more cases than are listed here.',
    );
  });

  it('says the related cases are loading while the read is open', async () => {
    itemCases.mockReturnValue(new Promise(() => undefined));
    const fixture = TestBed.createComponent(ChecklistReviewTabComponent);
    fixture.componentRef.setInput('projectId', PROJECT);
    fixture.componentRef.setInput('itemId', ITEM);
    // The open read keeps the fixture unstable, so the DOM is read after each pass.
    await vi.waitFor(() => {
      fixture.detectChanges();
      const value = (fixture.nativeElement as HTMLElement).querySelector(
        '[data-review-context="related-cases"] dd',
      );
      expect(value?.textContent?.trim()).toBe('Loading related cases…');
    });
  });

  it('renders the supplied operation in the localized change description', async () => {
    const { ui } = await mountView();
    expect(await ui.overlayText('[data-pending-preview-content] [hlmDialogDescription]')).toBe(
      locale === 'vi' ? VI['authoring.pending-changes.comment-label'] : 'Comment',
    );
  });

  it('renders the change identifier with the shared copy primitive', async () => {
    const { ui } = await mountView();
    expect(await ui.value('fact', 'change-id')).toContain(CHANGE);
    expect(await ui.overlayCount('[data-review-fact="change-id"] app-copyable-identifier')).toBe(1);
  });

  it('renders the supplied author membership identifier without substituting a name', async () => {
    const { ui } = await mountView();
    expect(await ui.value('fact', 'author-id')).toContain(AUTHOR);
    expect(await ui.fact('fact', 'author-id')).toContain(
      locale === 'vi' ? VI['authoring.review-context.author-id'] : 'Author membership id',
    );
    expect(await ui.overlayCount('[data-review-fact="author-id"] app-copyable-identifier')).toBe(1);
  });

  it('marks the unavailable author display name as Not provided', async () => {
    const { ui } = await mountView();
    expect(await ui.value('fact', 'author-name')).toBe(
      locale === 'vi' ? VI['authoring.review-context.not-provided'] : 'Not provided',
    );
  });

  it.each([
    ['manual', 'Manual', 'Thủ công'],
    ['ai', 'AI', 'AI'],
    ['import', 'Import', 'Nhập'],
  ] as const)(
    'renders supplied source %s with a shared status primitive',
    async (source, en, vi) => {
      const { ui } = await mountView({ ...ROW, source });
      expect(await ui.value('fact', 'source')).toContain(locale === 'vi' ? vi : en);
      expect(await ui.value('fact', 'source')).toContain(source);
      expect(await ui.overlayCount('[data-review-fact="source"] app-status-pill')).toBe(1);
    },
  );

  it.each([
    ['pending', 'Queued', 'Đang chờ'],
    ['applied', 'Applied', 'Đã áp dụng'],
    ['discarded', 'Discarded', 'Đã loại bỏ'],
  ] as const)(
    'renders supplied state %s without inferring case approval',
    async (state, en, vi) => {
      const { ui } = await mountView({ ...ROW, state });
      expect(await ui.value('fact', 'state')).toContain(locale === 'vi' ? vi : en);
      expect(await ui.value('fact', 'state')).toContain(state);
      expect(await ui.overlayCount('[data-review-fact="state"] app-status-pill')).toBe(1);
    },
  );

  it('renders unknown source and state values as raw provenance text', async () => {
    // A newer server may send an enum value this build does not list yet.
    const row: UnlistedEnumRow = { ...ROW, source: 'future_source', state: 'future_state' };
    const { ui } = await mountView(row);
    expect(await ui.value('fact', 'source')).toBe('future_source');
    expect(await ui.value('fact', 'state')).toBe('future_state');
  });

  it('renders the supplied target base version with the shared number primitive', async () => {
    const { ui } = await mountView();
    expect(await ui.value('fact', 'base-version')).toBe('7');
    expect(await ui.overlayCount('[data-review-fact="base-version"] app-number-value')).toBe(1);
  });

  it('renders the supplied creation instant as absolute UTC time', async () => {
    const { ui } = await mountView();
    expect(await ui.timestamp()).toBe(ROW.created_at);
    expect(await ui.value('fact', 'created-at')).toContain('2026');
    expect(await ui.value('fact', 'created-at')).toContain('UTC');
  });

  it('renders the supplied change reason without replacing it with a label', async () => {
    const { ui } = await mountView();
    expect(await ui.value('fact', 'reason')).toBe(ROW.reason);
  });

  it('keeps an absent optional reason distinct from contract facts that are Not provided', async () => {
    const { ui } = await mountView({ ...ROW, reason: null });
    expect(await ui.value('fact', 'reason')).toBe(
      locale === 'vi' ? VI['authoring.pending-changes.reason-unset'] : 'Not set',
    );
  });

  it('renders the supplied comment as inert text below the provenance facts', async () => {
    const { ui } = await mountView();
    expect(await ui.overlayText('[data-pending-preview-content] [data-review-comment-body]')).toBe(
      'A server-supplied comment',
    );
  });

  it('keeps all eight labelled facts in the summary and history definition lists', async () => {
    const { ui } = await mountView();
    expect(await ui.overlayCount('[data-pending-preview-content] dl.hlm-field-grid')).toBe(2);
    expect(await ui.overlayCount('[data-pending-preview-content] dl.hlm-field-grid dt')).toBe(8);
    expect(await ui.overlayCount('[data-pending-preview-content] dl.hlm-field-grid dd')).toBe(8);
  });

  it('does not expose parent or row facts without authoring read permission', async () => {
    readable.set(false);
    const { ui } = await mount();
    expect(await ui.count('[data-review-context]')).toBe(0);
    expect(await ui.count('[data-review-change]')).toBe(0);
    expect(listPending).not.toHaveBeenCalled();
  });

  it.each(['light', 'dark'])(
    'has zero axe violations for context and provenance in %s',
    async (theme) => {
      document.documentElement.setAttribute('data-theme', theme);
      const { fixture, ui } = await mount();
      const root = fixture.nativeElement as HTMLElement;
      document.body.append(root);
      expect(await ui.count('[data-review-context="parent-item"]')).toBe(1);
      const contextResult = await axe.run(root, AXE_JSDOM_RUN_OPTIONS);
      expect(
        formatViolations(unexceptedViolations(contextResult.violations, A11Y_EXCEPTIONS)),
      ).toEqual([]);
      await ui.click('[data-review-change]');
      expect(await ui.overlayCount('[data-pending-preview-content] dl.hlm-field-grid')).toBe(2);
      const dialog = document.querySelector<HTMLElement>('[role="dialog"]');
      if (!dialog) throw new Error('Expected the change details dialog');
      const result = await axe.run(dialog, AXE_JSDOM_RUN_OPTIONS);
      expect(result.passes.some((rule) => rule.id === 'definition-list')).toBe(true);
      expect(formatViolations(unexceptedViolations(result.violations, A11Y_EXCEPTIONS))).toEqual(
        [],
      );
    },
  );
});
