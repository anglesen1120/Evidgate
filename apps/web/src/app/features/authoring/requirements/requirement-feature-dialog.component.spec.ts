import { ComponentHarness, TestKey } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { AuthoringTreeResponse, NodeDto } from '@evidgate/sdk';

import { ApiRequestError, type ApiErrorKind } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { apiError } from '../../../shared/testing/http-data.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementFeatureDialogComponent } from './requirement-feature-dialog.component';

const module_: NodeDto = {
  node_id: '018f0000-0000-7000-8000-000000000401',
  parent_id: null,
  kind: 'module',
  title: 'Payments',
  position: 0,
  version: 1,
  child_count: 0,
  item_count: 0,
};
const roots = (items: NodeDto[]): AuthoringTreeResponse => ({ items, next_cursor: null });

function refusal(
  kind: ApiErrorKind,
  status: number,
  retryable: boolean,
  retryAfterSeconds: number | null = null,
): ApiRequestError {
  return new ApiRequestError({ ...apiError(kind, status).error, retryable, retryAfterSeconds });
}

class PickerHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"]';
  readonly loading = this.locatorForOptional('app-loading-pattern');
  readonly empty = this.locatorForOptional('app-empty-pattern');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly errorRetry = this.locatorForOptional('app-error-pattern button');
  readonly waitRetry = this.locatorForOptional('app-retry-after button');
  readonly treeButtons = this.locatorForAll('[data-feature-tree] button');
  readonly row = this.locatorForOptional(`[data-scope="${module_.node_id}"]`);
  readonly cancel = this.locatorFor('[data-feature-cancel]');

  async pressEscape(): Promise<void> {
    await (await this.host()).sendKeys(TestKey.ESCAPE);
  }
}

describe('RequirementFeatureDialogComponent', () => {
  provideLayoutTestStubs();
  const listTree = vi.fn<AuthoringDataService['listTree']>();
  const picked = vi.fn();
  const closed = vi.fn();

  beforeEach(() => {
    vi.resetAllMocks();
    listTree.mockResolvedValue(roots([module_]));
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: AuthoringDataService, useValue: { listTree } },
        { provide: SessionStore, useValue: { has: () => false } },
        { provide: Router, useValue: { navigate: vi.fn() } },
      ],
    });
  });

  afterEach(() => vi.useRealTimers());

  async function open() {
    const fixture = TestBed.createComponent(RequirementFeatureDialogComponent);
    fixture.componentRef.setInput('scope', { orgId: 'o1', projectId: 'p1' });
    fixture.componentInstance.picked.subscribe(picked);
    fixture.componentInstance.closed.subscribe(closed);
    await fixture.whenStable();
    const picker =
      await TestbedHarnessEnvironment.documentRootLoader(fixture).getHarness(PickerHarness);
    return { fixture, picker };
  }

  it('shows the loading pattern, not an empty tree, until the roots are read', async () => {
    let settle: (page: AuthoringTreeResponse) => void = () => undefined;
    listTree.mockReturnValue(new Promise((resolve) => (settle = resolve)));
    const { picker } = await open();

    expect(await picker.loading()).not.toBeNull();
    expect(await picker.empty()).toBeNull();

    settle(roots([module_]));
    await vi.waitFor(async () => expect(await picker.row()).not.toBeNull());
    expect(await picker.loading()).toBeNull();
  });

  it('says the tree is empty and offers a reader nothing to create', async () => {
    listTree.mockResolvedValue(roots([]));

    const { picker } = await open();

    expect(await (await picker.empty())!.text()).toContain('Someone who can edit the feature tree');
    expect(await picker.treeButtons()).toEqual([]);
  });

  it('shows a 403 as forbidden with no retry', async () => {
    listTree.mockRejectedValue(refusal('forbidden', 403, false));

    const { picker } = await open();

    expect(await picker.forbidden()).not.toBeNull();
    expect(await picker.treeButtons()).toEqual([]);
  });

  it('reads again when Retry follows a network failure', async () => {
    listTree.mockRejectedValueOnce(refusal('network', 0, true));
    const { picker } = await open();

    await (await picker.errorRetry())!.click();

    expect(listTree).toHaveBeenCalledTimes(2);
    expect(await picker.row()).not.toBeNull();
  });

  it('reads again after a 429 only once its Retry-After has passed', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    listTree.mockRejectedValueOnce(refusal('rate_limited', 429, true, 30));
    const { picker } = await open();
    const retry = (await picker.waitRetry())!;

    expect(await retry.getProperty<boolean>('disabled')).toBe(true);
    await retry.click();
    expect(listTree).toHaveBeenCalledTimes(1);

    await vi.advanceTimersByTimeAsync(30_000);
    await (await picker.waitRetry())!.click();

    expect(listTree).toHaveBeenCalledTimes(2);
    expect(await picker.row()).not.toBeNull();
  });

  it('picks the focused row by its name', async () => {
    const { picker } = await open();
    const row = (await picker.row())!;
    await row.focus();

    expect(await row.isFocused()).toBe(true);
    expect(await row.text()).toContain('Payments');
    await row.click();

    expect(picked).toHaveBeenCalledExactlyOnceWith(module_.node_id);
  });

  it.each(['Cancel', 'Escape'])('closes on %s without picking', async (way) => {
    const { fixture, picker } = await open();

    if (way === 'Cancel') await (await picker.cancel()).click();
    else await picker.pressEscape();
    await fixture.whenStable();

    await vi.waitFor(() => expect(closed).toHaveBeenCalled());
    expect(picked).not.toHaveBeenCalled();
  });
});
