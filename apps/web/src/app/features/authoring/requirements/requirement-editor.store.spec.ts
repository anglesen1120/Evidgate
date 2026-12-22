import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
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
    expect(updateRequirement).not.toHaveBeenCalled();
    expect(deleteRequirement).not.toHaveBeenCalled();
  });

  it('shows a removed requirement as read only', async () => {
    getRequirement.mockResolvedValue(
      headOf({ deleted_at: '2026-11-03T12:00:00Z', version: 6 }, '"6"'),
    );
    const { store } = await mount();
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

  function apiError(extra: Partial<ApiError>): ApiRequestError {
    return new ApiRequestError({
      kind: 'validation',
      status: 422,
      code: 'request_invalid',
      message: 'Refused',
      requestId: null,
      retryable: false,
      details: [],
      retryAfterSeconds: null,
      ...extra,
    });
  }

  it('does not write a save that finishes after another requirement is opened', async () => {
    const deferred = deferredMock();
    updateRequirement.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    store.edit({ title: 'Mine' });
    const pending = store.save();
    getRequirement.mockImplementation((_p: string, id: string) =>
      Promise.resolve(headOf({ requirement_id: id, title: 'Requirement ' + id }, '"6"')),
    );
    route.requirementId.set('r2');
    await fixture.whenStable();
    deferred.resolve({ requirement_id: 'r1', version_no: 3 });
    expect(await pending).toEqual({ kind: 'abandoned' });
    await fixture.whenStable();
    expect(store.base()?.view.requirement_id).toBe('r2');
    expect(store.base()?.etag).toBe('"6"');
    expect(store.draft()?.title).toBe('Requirement r2');
    expect(store.savedVersionNo()).toBeNull();
    expect(store.failure()).toBeNull();
    expect(noteChanged).toHaveBeenCalledTimes(1);
  });

  it('does not put a late 412 of one requirement on the next', async () => {
    const deferred = deferredMock();
    updateRequirement.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    store.edit({ title: 'Mine' });
    const pending = store.save();
    getRequirement.mockImplementation((_p: string, id: string) =>
      Promise.resolve(headOf({ requirement_id: id, title: 'Requirement ' + id }, '"7"')),
    );
    route.requirementId.set('r2');
    await fixture.whenStable();
    deferred.reject(
      new RequirementConflict(
        apiError({ kind: 'precondition_failed', status: 412 }).error,
        headOf({ requirement_id: 'r1', title: 'Theirs' }, '"9"'),
      ),
    );
    expect(await pending).toEqual({ kind: 'refused' });
    expect(store.conflict()).toBeNull();
    expect(store.failure()).toBeNull();
    expect(store.base()?.view.requirement_id).toBe('r2');
  });

  it('clears the saved version and the refusal when another requirement opens', async () => {
    const { fixture, store } = await mount();
    store.edit({ title: 'Pay by card' });
    getRequirement.mockResolvedValue(headOf({ title: 'Pay by card', version: 6 }, '"6"'));
    await store.save();
    expect(store.savedVersionNo()).toBe(3);
    updateRequirement.mockRejectedValueOnce(failure('validation'));
    store.edit({ title: 'Again' });
    await store.save();
    expect(store.failure()?.kind).toBe('validation');
    getRequirement.mockResolvedValue(
      headOf({ requirement_id: 'r2', title: 'Requirement r2' }, '"8"'),
    );
    route.requirementId.set('r2');
    await fixture.whenStable();
    expect(store.savedVersionNo()).toBeNull();
    expect(store.failure()).toBeNull();
  });

  it('keeps text typed while a save is in flight, rebasing only untouched fields', async () => {
    const deferred = deferredMock();
    updateRequirement.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    store.edit({ title: 'Mine', body: 'First' });
    const pending = store.save();
    expect(store.editable()).toBe(true);
    expect(store.canEdit()).toBe(false);
    store.edit({ body: 'Typed meanwhile' });
    getRequirement.mockResolvedValue(headOf({ title: 'Mine', body: 'First', version: 6 }, '"6"'));
    deferred.resolve({ requirement_id: 'r1', version_no: 3 });
    expect(await pending).toEqual({ kind: 'saved', versionNo: 3 });
    await fixture.whenStable();
    expect(store.draft()?.body).toBe('Typed meanwhile');
    expect(store.draft()?.title).toBe('Mine');
    expect(store.base()?.view.body).toBe('First');
    expect(store.dirty()).toBe(true);
  });

  it('maps a 422 to field errors, including a parent cycle, and clears one when edited', async () => {
    const { store } = await mount();
    store.edit({ parent_requirement_id: 'r1' });
    updateRequirement.mockRejectedValueOnce(
      apiError({
        details: [
          { path: '/parent_requirement_id', reason: 'cycle' },
          { path: '/title', reason: 'length' },
        ],
      }),
    );
    expect(await store.save()).toEqual({ kind: 'refused' });
    expect(store.fieldErrors()).toEqual({ parent_requirement_id: 'cycle', title: 'length' });
    expect(store.failure()?.kind).toBe('validation');
    store.edit({ parent_requirement_id: null });
    expect(store.fieldErrors()).toEqual({ title: 'length' });
  });

  it('reports a body at the size limit from 422 and a body too large from 413', async () => {
    const { store } = await mount();
    store.edit({ body: 'x'.repeat(20_001) });
    updateRequirement.mockRejectedValueOnce(
      apiError({ details: [{ path: '/body', reason: 'length' }] }),
    );
    await store.save();
    expect(store.fieldErrors()).toEqual({ body: 'length' });
    store.edit({ body: 'shorter' });
    expect(store.fieldErrors()).toEqual({});
    updateRequirement.mockRejectedValueOnce(
      apiError({ kind: 'payload_too_large', status: 413, code: 'payload_too_large' }),
    );
    await store.save();
    expect(store.fieldErrors()).toEqual({ body: 'too_large' });
  });

  it('holds a save during Retry-After and says why instead of failing silently', async () => {
    const { store } = await mount();
    store.edit({ title: 'Mine' });
    updateRequirement.mockRejectedValueOnce(
      apiError({
        kind: 'rate_limited',
        status: 429,
        code: 'rate_limited',
        retryable: true,
        retryAfterSeconds: 5,
      }),
    );
    expect(await store.save()).toEqual({ kind: 'refused' });
    expect(store.failure()?.kind).toBe('rate_limited');
    expect(store.waiting()).toBe(true);
    expect(store.retryAfterSeconds()).toBe(5);
    updateRequirement.mockClear();
    expect(await store.save()).toEqual({ kind: 'waiting', retryAfterSeconds: 5 });
    expect(updateRequirement).not.toHaveBeenCalled();
    store.retryWait.clear();
  });

  it('records the created version and carries it to the created requirement', async () => {
    route.mode.set('new');
    route.requirementId.set(null);
    const { fixture, store } = await mount();
    store.edit({ title: 'New story' });
    expect(await store.save()).toEqual({ kind: 'created', requirementId: 'r9', versionNo: 1 });
    expect(store.savedVersionNo()).toBe(1);
    getRequirement.mockResolvedValue(headOf({ requirement_id: 'r9', title: 'New story' }, '"1"'));
    route.mode.set('selected');
    route.requirementId.set('r9');
    await fixture.whenStable();
    expect(store.base()?.view.requirement_id).toBe('r9');
    expect(store.savedVersionNo()).toBe(1);
  });

  it('carries text typed during a create onto the created requirement', async () => {
    const deferred = deferredMock();
    createRequirement.mockImplementationOnce(() => deferred.promise);
    route.mode.set('new');
    route.requirementId.set(null);
    const { fixture, store } = await mount();
    store.edit({ title: 'New story' });
    const pending = store.save();
    store.edit({ body: 'Typed during create' });
    deferred.resolve({ requirement_id: 'r9', version_no: 1 });
    expect(await pending).toEqual({ kind: 'created', requirementId: 'r9', versionNo: 1 });
    getRequirement.mockResolvedValue(
      headOf({ requirement_id: 'r9', title: 'New story', body: '' }, '"1"'),
    );
    route.mode.set('selected');
    route.requirementId.set('r9');
    await fixture.whenStable();
    expect(store.base()?.view.requirement_id).toBe('r9');
    expect(store.draft()?.title).toBe('New story');
    expect(store.draft()?.body).toBe('Typed during create');
    expect(store.dirty()).toBe(true);
    expect(store.savedVersionNo()).toBe(1);
  });

  it('keeps typing when the post-save re-read fails and the head is reloaded', async () => {
    const deferred = deferredMock();
    updateRequirement.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    store.edit({ title: 'Mine', body: 'First' });
    const pending = store.save();
    store.edit({ body: 'Typed' });
    getRequirement.mockRejectedValueOnce(failure('unavailable'));
    getRequirement.mockResolvedValue(
      headOf({ title: 'Mine', body: 'Server body', version: 6 }, '"6"'),
    );
    deferred.resolve({ requirement_id: 'r1', version_no: 3 });
    expect(await pending).toEqual({ kind: 'saved', versionNo: 3 });
    await fixture.whenStable();
    expect(store.base()?.etag).toBe('"6"');
    expect(store.draft()?.title).toBe('Mine');
    expect(store.draft()?.body).toBe('Typed');
  });

  it('does not write the post-save re-read when another requirement was opened in between', async () => {
    const update = deferredMock();
    updateRequirement.mockImplementationOnce(() => update.promise);
    getRequirement.mockReset().mockResolvedValueOnce(headOf());
    const { fixture, store } = await mount();
    store.edit({ title: 'Mine' });
    const reread = deferredMock();
    getRequirement.mockImplementationOnce(() => reread.promise);
    const pending = store.save();
    update.resolve({ requirement_id: 'r1', version_no: 3 });
    await Promise.resolve();
    await Promise.resolve();
    getRequirement.mockResolvedValue(
      headOf({ requirement_id: 'r2', title: 'Requirement r2', body: 'B body' }, '"7"'),
    );
    route.requirementId.set('r2');
    await fixture.whenStable();
    reread.resolve(headOf({ requirement_id: 'r1', title: 'Mine', body: 'A body' }, '"6"'));
    expect(await pending).toEqual({ kind: 'saved', versionNo: 3 });
    await fixture.whenStable();
    expect(store.base()?.view.requirement_id).toBe('r2');
    expect(store.base()?.etag).toBe('"7"');
    expect(store.draft()?.title).toBe('Requirement r2');
    expect(store.draft()?.body).toBe('B body');
    expect(store.savedVersionNo()).toBeNull();
  });

  it('does not write a create that finishes after leaving the new form', async () => {
    const deferred = deferredMock();
    createRequirement.mockImplementationOnce(() => deferred.promise);
    route.mode.set('new');
    route.requirementId.set(null);
    const { fixture, store } = await mount();
    store.edit({ title: 'New story' });
    const pending = store.save();
    getRequirement.mockResolvedValue(
      headOf({ requirement_id: 'r1', title: 'Requirement r1' }, '"5"'),
    );
    route.mode.set('selected');
    route.requirementId.set('r1');
    await fixture.whenStable();
    deferred.resolve({ requirement_id: 'r9', version_no: 1 });
    expect(await pending).toEqual({ kind: 'abandoned' });
    expect(store.savedVersionNo()).toBeNull();
    expect(store.base()?.view.requirement_id).toBe('r1');
    expect(store.draft()?.title).toBe('Requirement r1');
  });
});
