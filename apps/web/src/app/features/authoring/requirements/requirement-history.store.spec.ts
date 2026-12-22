import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementHistoryStore } from './requirement-history.store';
import {
  RequirementsDataService,
  type RequirementHead,
} from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import {
  failure,
  fakeRoute,
  headOf,
  NARROW_ALLOWED,
  RequirementsSpecHost,
  versionRow,
} from './requirements.testing';

/** Pending promise whose settlement the spec controls; the TS lib here predates Promise.withResolvers. */
function deferredMock() {
  let resolve!: (value: unknown) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<unknown>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

describe('RequirementHistoryStore', () => {
  const route = fakeRoute();
  const editor = {
    base: signal<RequirementHead | undefined>(undefined),
    removed: signal(false),
    dirty: signal(false),
    busy: signal(false),
    head: { reload: vi.fn() },
  };
  const listRequirementVersions = vi.fn();
  const restoreRequirement = vi.fn();
  const noteChanged = vi.fn();
  beforeEach(() => {
    route.scope.set({ orgId: 'o1', projectId: 'p1' });
    route.requirementId.set('r1');
    route.mode.set('selected');
    route.panel.set('history');
    route.canWrite.set(true);
    editor.base.set(headOf());
    editor.removed.set(false);
    editor.dirty.set(false);
    editor.busy.set(false);
    editor.head.reload.mockReset();
    noteChanged.mockReset();
    listRequirementVersions
      .mockReset()
      .mockResolvedValue({ items: [versionRow(3), versionRow(2)], next_cursor: 'older' });
    restoreRequirement.mockReset().mockResolvedValue({ requirement_id: 'r1', version_no: 4 });
    TestBed.configureTestingModule({
      imports: [RequirementsSpecHost],
      providers: [
        provideZonelessChangeDetection(),
        RequirementHistoryStore,
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementEditorStore, useValue: editor },
        { provide: RequirementsStore, useValue: { noteChanged } },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        { provide: RETAINED_ROWS_CAP, useValue: 3 },
        {
          provide: RequirementsDataService,
          useValue: { listRequirementVersions, restoreRequirement },
        },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount() {
    const fixture = TestBed.createComponent(RequirementsSpecHost);
    const store = TestBed.inject(RequirementHistoryStore);
    await fixture.whenStable();
    return { fixture, store };
  }

  it('reads nothing while another panel is shown', async () => {
    route.panel.set('editor');
    const { store } = await mount();
    expect(listRequirementVersions).not.toHaveBeenCalled();
    expect(store.status()).toBe('idle');
  });

  it('reads the newest page when the History panel is open', async () => {
    const { store } = await mount();
    expect(listRequirementVersions).toHaveBeenCalledWith(
      'p1',
      'r1',
      { limit: 20 },
      expect.any(AbortSignal),
    );
    expect(store.versions().map((row) => row.version_no)).toEqual([3, 2]);
    expect(store.hasMore()).toBe(true);
    expect(store.status()).toBe('ready');
  });

  it('pages older versions by the cursor it was promised and drops a repeated row', async () => {
    const { store } = await mount();
    listRequirementVersions.mockResolvedValueOnce({
      items: [versionRow(2), versionRow(1)],
      next_cursor: null,
    });
    await store.loadMore();
    expect(listRequirementVersions).toHaveBeenLastCalledWith('p1', 'r1', {
      cursor: 'older',
      limit: 20,
    });
    expect(store.versions().map((row) => row.version_no)).toEqual([3, 2, 1]);
    expect(store.hasMore()).toBe(false);
  });

  it('refuses a repeated cursor and keeps the versions shown', async () => {
    const { store } = await mount();
    listRequirementVersions.mockResolvedValueOnce({ items: [versionRow(1)], next_cursor: 'older' });
    await store.loadMore();
    expect(store.moreError()?.code).toBe('cursor_repeated');
    expect(store.versions()).toHaveLength(2);
  });

  it('stops at the retention cap', async () => {
    const { store } = await mount();
    listRequirementVersions.mockResolvedValueOnce({
      items: [versionRow(1), versionRow(0)],
      next_cursor: 'more',
    });
    await store.loadMore();
    expect(store.versions()).toHaveLength(3);
    expect(store.capped()).toBe(true);
    expect(store.hasMore()).toBe(false);
  });

  it('starts over for another requirement instead of appending to the first', async () => {
    const { store } = await mount();
    expect(store.versions()).toHaveLength(2);
    listRequirementVersions.mockImplementation(() => new Promise(() => undefined));
    route.requirementId.set('r2');
    TestBed.tick();
    expect(store.versions()).toEqual([]);
    expect(store.status()).toBe('loading');
  });

  it('keeps the versions and marks them stale when a refresh fails', async () => {
    const { fixture, store } = await mount();
    expect(store.versions()).toHaveLength(2);
    listRequirementVersions.mockRejectedValue(failure('unavailable'));
    store.reload();
    await fixture.whenStable();
    expect(store.versions()).toHaveLength(2);
    expect(store.readStale()).toBe(true);
  });

  it('restores under the head ETag with a reason, then reloads the head and the list', async () => {
    const { store } = await mount();
    expect(store.canRestore()).toBe(true);
    expect(await store.restore('v2', 'Back to the agreed wording')).toBe(true);
    const [project, id, body, etag] = restoreRequirement.mock.calls[0] as unknown[];
    expect([project, id, etag]).toEqual(['p1', 'r1', '"5"']);
    expect(body).toEqual({ version_id: 'v2', reason: 'Back to the agreed wording' });
    expect(store.restoredVersionNo()).toBe(4);
    expect(editor.head.reload).toHaveBeenCalledTimes(1);
    expect(noteChanged).toHaveBeenCalledTimes(1);
  });

  it('does not restore without a reason, with unsaved edits, or on a removed requirement', async () => {
    const { store } = await mount();
    expect(await store.restore('v2', '   ')).toBe(false);
    editor.dirty.set(true);
    expect(store.canRestore()).toBe(false);
    expect(await store.restore('v2', 'Reason')).toBe(false);
    editor.dirty.set(false);
    editor.removed.set(true);
    expect(await store.restore('v2', 'Reason')).toBe(false);
    route.canWrite.set(false);
    editor.removed.set(false);
    expect(await store.restore('v2', 'Reason')).toBe(false);
    expect(restoreRequirement).not.toHaveBeenCalled();
  });

  it('reads the head again after a 412 and shows the refusal', async () => {
    const { store } = await mount();
    restoreRequirement.mockRejectedValueOnce(failure('precondition_failed'));
    expect(await store.restore('v2', 'Reason')).toBe(false);
    expect(store.restoreFailure()?.kind).toBe('precondition_failed');
    expect(editor.head.reload).toHaveBeenCalledTimes(1);
    expect(noteChanged).not.toHaveBeenCalled();
    expect(store.restoring()).toBe(false);
  });

  it('clears the restored version, the refusal and paging state when another requirement opens', async () => {
    const { fixture, store } = await mount();
    listRequirementVersions.mockResolvedValueOnce({ items: [versionRow(1)], next_cursor: 'older' });
    await store.loadMore();
    expect(store.moreError()?.code).toBe('cursor_repeated');
    restoreRequirement.mockResolvedValueOnce({ requirement_id: 'r1', version_no: 4 });
    expect(await store.restore('v2', 'Reason')).toBe(true);
    expect(store.restoredVersionNo()).toBe(4);
    listRequirementVersions.mockResolvedValue({ items: [versionRow(9)], next_cursor: null });
    route.requirementId.set('r2');
    await fixture.whenStable();
    expect(store.restoredVersionNo()).toBeNull();
    expect(store.moreError()).toBeNull();
    expect(store.restoreFailure()).toBeNull();
    expect(store.loadingMore()).toBe(false);
  });

  it('clears a restore refusal when another requirement opens', async () => {
    const { fixture, store } = await mount();
    restoreRequirement.mockRejectedValueOnce(failure('precondition_failed'));
    expect(await store.restore('v2', 'Reason')).toBe(false);
    expect(store.restoreFailure()?.kind).toBe('precondition_failed');
    listRequirementVersions.mockResolvedValue({ items: [versionRow(9)], next_cursor: null });
    route.requirementId.set('r2');
    await fixture.whenStable();
    expect(store.restoreFailure()).toBeNull();
  });

  it('surfaces a second 412 on restore again and keeps a dismissed refusal closed', async () => {
    const { store } = await mount();
    const same = failure('precondition_failed');
    restoreRequirement.mockRejectedValue(same);
    expect(await store.restore('v2', 'Reason')).toBe(false);
    const first = store.restoreFailure();
    expect(first?.kind).toBe('precondition_failed');
    store.dismissRestoreFailure();
    expect(store.restoreFailure()).toBeNull();
    expect(await store.restore('v2', 'Reason')).toBe(false);
    expect(store.restoreFailure()).not.toBeNull();
    expect(store.restoreFailure()).not.toBe(first);
    store.dismissRestoreFailure();
    expect(store.restoreFailure()).toBeNull();
  });

  it('does not write a restore that finishes after another requirement is opened', async () => {
    const deferred = deferredMock();
    restoreRequirement.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    const pending = store.restore('v2', 'Reason');
    listRequirementVersions.mockResolvedValue({ items: [versionRow(7)], next_cursor: null });
    route.requirementId.set('r2');
    await fixture.whenStable();
    editor.head.reload.mockClear();
    deferred.resolve({ requirement_id: 'r1', version_no: 4 });
    expect(await pending).toBe(true);
    await fixture.whenStable();
    expect(store.restoredVersionNo()).toBeNull();
    expect(store.versions().map((row) => row.version_no)).toEqual([7]);
    expect(editor.head.reload).not.toHaveBeenCalled();
  });

  it('does not put a late restore 412 on the next requirement', async () => {
    const deferred = deferredMock();
    restoreRequirement.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    const pending = store.restore('v2', 'Reason');
    listRequirementVersions.mockResolvedValue({ items: [versionRow(7)], next_cursor: null });
    route.requirementId.set('r2');
    await fixture.whenStable();
    editor.head.reload.mockClear();
    deferred.reject(failure('precondition_failed'));
    expect(await pending).toBe(false);
    expect(store.restoreFailure()).toBeNull();
    expect(editor.head.reload).not.toHaveBeenCalled();
  });
});
