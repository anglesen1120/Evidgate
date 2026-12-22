import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import {
  RequirementConflict,
  RequirementsDataService,
} from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import {
  failure,
  fakeRoute,
  headOf,
  NARROW_ALLOWED,
  RequirementsSpecHost,
} from './requirements.testing';

describe('RequirementEditorStore', () => {
  const route = fakeRoute();
  const getRequirement = vi.fn();
  const createRequirement = vi.fn();
  const updateRequirement = vi.fn();
  const deleteRequirement = vi.fn();
  const noteChanged = vi.fn();
  beforeEach(() => {
    route.scope.set({ orgId: 'o1', projectId: 'p1' });
    route.requirementId.set('r1');
    route.mode.set('selected');
    route.parentId.set(null);
    route.canWrite.set(true);
    getRequirement.mockReset().mockResolvedValue(headOf());
    createRequirement.mockReset().mockResolvedValue({ requirement_id: 'r9', version_no: 1 });
    updateRequirement.mockReset().mockResolvedValue({ requirement_id: 'r1', version_no: 3 });
    deleteRequirement.mockReset().mockResolvedValue(undefined);
    noteChanged.mockReset();
    TestBed.configureTestingModule({
      imports: [RequirementsSpecHost],
      providers: [
        provideZonelessChangeDetection(),
        RequirementEditorStore,
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsStore, useValue: { noteChanged } },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        {
          provide: RequirementsDataService,
          useValue: { getRequirement, createRequirement, updateRequirement, deleteRequirement },
        },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount() {
    const fixture = TestBed.createComponent(RequirementsSpecHost);
    const store = TestBed.inject(RequirementEditorStore);
    await fixture.whenStable();
    return { fixture, store };
  }

  it('opens the head with its ETag and a clean draft', async () => {
    const { store } = await mount();
    expect(getRequirement).toHaveBeenCalledWith('p1', 'r1', expect.any(AbortSignal));
    expect(store.base()?.etag).toBe('"5"');
    expect(store.draft()?.title).toBe('Requirement r1');
    expect(store.dirty()).toBe(false);
    expect(store.canEdit()).toBe(true);
  });

  it('sends only the changed fields under the ETag it read, then reads the head again', async () => {
    const { store } = await mount();
    store.edit({ title: 'Pay by card', reason: 'Clearer title' });
    expect(store.dirty()).toBe(true);
    getRequirement.mockResolvedValue(headOf({ title: 'Pay by card', version: 6 }, '"6"'));
    const result = await store.save();
    expect(result).toEqual({ kind: 'saved', versionNo: 3 });
    const [project, id, body, etag, key] = updateRequirement.mock.calls[0] as unknown[];
    expect([project, id, etag]).toEqual(['p1', 'r1', '"5"']);
    expect(body).toEqual({ title: 'Pay by card', reason: 'Clearer title' });
    expect(typeof key).toBe('string');
    expect(store.base()?.etag).toBe('"6"');
    expect(noteChanged).toHaveBeenCalledTimes(1);
  });

  it('sends nothing when the draft equals the head', async () => {
    const { store } = await mount();
    expect(await store.save()).toEqual({ kind: 'unchanged' });
    expect(updateRequirement).not.toHaveBeenCalled();
  });

  it('keeps the draft and the ETag it read when the head moved (412)', async () => {
    const { store } = await mount();
    store.edit({ title: 'Mine' });
    const theirs = headOf({ title: 'Theirs', version: 6 }, '"6"');
    updateRequirement.mockRejectedValueOnce(
      new RequirementConflict(failure('precondition_failed').error, theirs),
    );
    expect(await store.save()).toEqual({ kind: 'refused' });
    expect(store.draft()?.title).toBe('Mine');
    expect(store.base()?.etag).toBe('"5"');
    expect(store.conflict()?.current?.view.title).toBe('Theirs');
    expect(store.failure()?.kind).toBe('precondition_failed');
    // Nothing is sent again, and the draft cannot change, until the visitor chooses.
    expect(await store.save()).toEqual({ kind: 'refused' });
    expect(updateRequirement).toHaveBeenCalledTimes(1);
    store.edit({ title: 'Ignored' });
    expect(store.draft()?.title).toBe('Mine');
  });

  it('replaces the draft with the head the refusal carried when asked to use the latest', async () => {
    const { store } = await mount();
    store.edit({ title: 'Mine' });
    updateRequirement.mockRejectedValueOnce(
      new RequirementConflict(
        failure('precondition_failed').error,
        headOf({ title: 'Theirs', version: 6 }, '"6"'),
      ),
    );
    await store.save();
    store.useLatest();
    expect(store.conflict()).toBeNull();
    expect(store.base()?.etag).toBe('"6"');
    expect(store.draft()?.title).toBe('Theirs');
    expect(store.dirty()).toBe(false);
  });

  it('keeps the draft when the conflict panel is closed, so the visitor can copy it', async () => {
    const { store } = await mount();
    store.edit({ title: 'Mine' });
    updateRequirement.mockRejectedValueOnce(
      new RequirementConflict(failure('precondition_failed').error, null),
    );
    await store.save();
    store.closeConflict();
    expect(store.conflict()).toBeNull();
    expect(store.draft()?.title).toBe('Mine');
  });

  it('reuses the Idempotency-Key for an identical retry after a retryable failure', async () => {
    const { store } = await mount();
    store.edit({ title: 'Mine' });
    updateRequirement.mockRejectedValueOnce(failure('unavailable'));
    await store.save();
    await store.save();
    const keys = updateRequirement.mock.calls.map((call) => (call as unknown[])[4]);
    expect(keys).toHaveLength(2);
    expect(keys[0]).toBe(keys[1]);
  });

  it('mints a new key once a refusal is definitive, even for the same body', async () => {
    const { store } = await mount();
    store.edit({ title: 'Mine' });
    updateRequirement.mockRejectedValueOnce(failure('validation'));
    await store.save();
    expect(store.failure()?.kind).toBe('validation');
    await store.save();
    const keys = updateRequirement.mock.calls.map((call) => (call as unknown[])[4]);
    expect(keys[0]).not.toBe(keys[1]);
  });

  it('creates from an empty draft that carries the parent from the URL', async () => {
    route.mode.set('new');
    route.requirementId.set(null);
    route.parentId.set('r7');
    const { store } = await mount();
    expect(getRequirement).not.toHaveBeenCalled();
    expect(store.draft()?.parent_requirement_id).toBe('r7');
    store.edit({ title: 'New story', kind: 'epic' });
    expect(await store.save()).toEqual({ kind: 'created', requirementId: 'r9', versionNo: 1 });
    const [project, body] = createRequirement.mock.calls[0] as unknown[];
    expect(project).toBe('p1');
    expect(body).toMatchObject({ title: 'New story', kind: 'epic', parent_requirement_id: 'r7' });
    expect(noteChanged).toHaveBeenCalledTimes(1);
  });

  it('refuses every write without the write grant, and offers no edit', async () => {
    route.canWrite.set(false);
    const { store } = await mount();
    expect(store.canEdit()).toBe(false);
    store.edit({ title: 'Mine' });
    expect(store.dirty()).toBe(false);
    expect(await store.save()).toEqual({ kind: 'refused' });
    expect(await store.remove()).toBe(false);
    expect(updateRequirement).not.toHaveBeenCalled();
    expect(deleteRequirement).not.toHaveBeenCalled();
  });

  it('removes under the ETag it read and then shows the removed requirement', async () => {
    const { store } = await mount();
    getRequirement.mockResolvedValue(
      headOf({ deleted_at: '2026-11-03T12:00:00Z', version: 6 }, '"6"'),
    );
    expect(await store.remove()).toBe(true);
    expect(deleteRequirement.mock.calls[0]?.slice(0, 3)).toEqual(['p1', 'r1', '"5"']);
    expect(store.removed()).toBe(true);
    expect(store.canEdit()).toBe(false);
    expect(await store.save()).toEqual({ kind: 'refused' });
  });

  it('keeps the head on screen when a refresh fails', async () => {
    const { fixture, store } = await mount();
    expect(store.base()?.etag).toBe('"5"');
    getRequirement.mockRejectedValue(failure('unavailable'));
    store.head.reload();
    await fixture.whenStable();
    expect(store.base()?.etag).toBe('"5"');
    expect(store.readStale()).toBe(true);
    expect(store.status()).toBe('ready');
  });

  it('reports an error, never an empty form, when the first read fails', async () => {
    getRequirement.mockRejectedValue(failure('not_found'));
    const { store } = await mount();
    expect(store.base()).toBeUndefined();
    expect(store.status()).toBe('error');
    expect(store.loadError()?.kind).toBe('not_found');
  });

  it('drops the head of the previous requirement when another is opened', async () => {
    const { store } = await mount();
    expect(store.base()?.view.requirement_id).toBe('r1');
    getRequirement.mockImplementation(() => new Promise(() => undefined));
    route.requirementId.set('r2');
    TestBed.tick();
    expect(store.base()).toBeUndefined();
    expect(store.status()).toBe('loading');
  });
});
