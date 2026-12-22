import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { failure, fakeRoute, listRow, RequirementsSpecHost } from './requirements.testing';

describe('RequirementsStore', () => {
  const route = fakeRoute();
  const listRequirements = vi.fn();
  beforeEach(() => {
    route.scope.set({ orgId: 'o1', projectId: 'p1' });
    listRequirements
      .mockReset()
      .mockResolvedValue({ items: [listRow('a'), listRow('b')], next_cursor: 'c1' });
    TestBed.configureTestingModule({
      imports: [RequirementsSpecHost],
      providers: [
        provideZonelessChangeDetection(),
        RequirementsStore,
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: { listRequirements } },
        { provide: RETAINED_ROWS_CAP, useValue: 3 },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount() {
    const fixture = TestBed.createComponent(RequirementsSpecHost);
    const store = TestBed.inject(RequirementsStore);
    await fixture.whenStable();
    return { fixture, store };
  }

  it('reads the first page of the open project with the page size', async () => {
    const { store } = await mount();
    expect(listRequirements).toHaveBeenCalledWith('p1', { limit: 20 }, expect.any(AbortSignal));
    expect(store.rows().map((row) => row.requirement_id)).toEqual(['a', 'b']);
    expect(store.status()).toBe('ready');
    expect(store.hasMore()).toBe(true);
  });

  it('reads nothing until the session has a readable project', async () => {
    route.scope.set(undefined);
    const { store } = await mount();
    expect(listRequirements).not.toHaveBeenCalled();
    expect(store.status()).toBe('idle');
  });

  it('appends the next page under the cursor it was promised', async () => {
    listRequirements.mockResolvedValueOnce({
      items: [listRow('a'), listRow('b')],
      next_cursor: 'c1',
    });
    const { store } = await mount();
    listRequirements.mockResolvedValueOnce({ items: [listRow('c')], next_cursor: null });
    await store.loadMore();
    expect(listRequirements).toHaveBeenLastCalledWith('p1', { cursor: 'c1', limit: 20 });
    expect(store.rows().map((row) => row.requirement_id)).toEqual(['a', 'b', 'c']);
    expect(store.hasMore()).toBe(false);
    expect(store.capped()).toBe(false);
  });

  it('stops at the retention cap and offers no further page', async () => {
    const { store } = await mount();
    listRequirements.mockResolvedValueOnce({
      items: [listRow('c'), listRow('d')],
      next_cursor: 'c2',
    });
    await store.loadMore();
    expect(store.rows().map((row) => row.requirement_id)).toEqual(['a', 'b', 'c']);
    expect(store.capped()).toBe(true);
    expect(store.nextCursor()).toBeNull();
    expect(store.hasMore()).toBe(false);
  });

  it('refuses a repeated cursor and keeps what is shown', async () => {
    const { store } = await mount();
    listRequirements.mockResolvedValueOnce({ items: [listRow('c')], next_cursor: 'c1' });
    await store.loadMore();
    expect(store.moreError()?.code).toBe('cursor_repeated');
    expect(store.rows()).toHaveLength(2);
    expect(store.nextCursor()).toBe('c1');
  });

  it('refuses a page that adds nothing yet promises more', async () => {
    const { store } = await mount();
    listRequirements.mockResolvedValueOnce({ items: [listRow('a')], next_cursor: 'c2' });
    await store.loadMore();
    expect(store.moreError()?.code).toBe('page_without_new_rows');
    expect(store.rows()).toHaveLength(2);
  });

  it('keeps the rows and says they may be out of date when a later page fails', async () => {
    const { store } = await mount();
    listRequirements.mockRejectedValueOnce(failure('unavailable'));
    await store.loadMore();
    expect(store.moreError()?.kind).toBe('unavailable');
    expect(store.rows()).toHaveLength(2);
    expect(store.loadingMore()).toBe(false);
  });

  it('sends one request when the same page is asked for twice at once', async () => {
    const { store } = await mount();
    listRequirements.mockClear();
    listRequirements.mockResolvedValue({ items: [listRow('c')], next_cursor: null });
    await Promise.all([store.loadMore(), store.loadMore()]);
    expect(listRequirements).toHaveBeenCalledTimes(1);
  });

  it('keeps the rows on screen when a refresh fails', async () => {
    const { fixture, store } = await mount();
    expect(store.rows()).toHaveLength(2);
    listRequirements.mockRejectedValue(failure('unavailable'));
    store.reload();
    await fixture.whenStable();
    expect(store.rows()).toHaveLength(2);
    expect(store.readStale()).toBe(true);
    expect(store.status()).toBe('ready');
  });

  it('reports an error, not an empty list, when the first read fails', async () => {
    listRequirements.mockRejectedValue(failure('unavailable'));
    const { store } = await mount();
    expect(store.rows()).toEqual([]);
    expect(store.status()).toBe('error');
    expect(store.error()?.kind).toBe('unavailable');
  });

  it('starts empty for another project instead of showing the first one', async () => {
    const { store } = await mount();
    expect(store.rows()).toHaveLength(2);
    listRequirements.mockImplementation(() => new Promise(() => undefined));
    route.scope.set({ orgId: 'o1', projectId: 'p2' });
    TestBed.tick();
    expect(store.rows()).toEqual([]);
    expect(store.status()).toBe('loading');
  });

  it('reads again with the new size, and ignores a size the server does not offer', async () => {
    const { fixture, store } = await mount();
    store.setPageSize(7);
    expect(store.pageSize()).toBe(20);
    store.setPageSize(50);
    await fixture.whenStable();
    expect(listRequirements).toHaveBeenLastCalledWith('p1', { limit: 50 }, expect.any(AbortSignal));
  });

  it('filters the loaded rows by title, reference and kind without another request', async () => {
    listRequirements.mockResolvedValue({
      items: [
        listRow('a', { title: 'Pay by card', external_ref: 'JIRA-1' }),
        listRow('b', { title: 'Refund', kind: 'epic' }),
        listRow('c', { title: 'Receipt', external_ref: 'jira-2' }),
      ],
      next_cursor: null,
    });
    const { store } = await mount();
    listRequirements.mockClear();
    store.setSearch('  jira ');
    expect(store.visibleRows().map((row) => row.requirement_id)).toEqual(['a', 'c']);
    store.setKindFilter('epic');
    expect(store.visibleRows()).toEqual([]);
    store.setSearch('');
    expect(store.visibleRows().map((row) => row.requirement_id)).toEqual(['b']);
    expect(store.filtering()).toBe(true);
    expect(listRequirements).not.toHaveBeenCalled();
  });

  it('finds a loaded row by its requirement id', async () => {
    listRequirements.mockResolvedValue({
      items: [listRow('req-7f3a', { title: 'Pay' }), listRow('req-9b2c', { title: 'Refund' })],
      next_cursor: null,
    });
    const { store } = await mount();
    store.setSearch(' 7F3A ');
    expect(store.visibleRows().map((row) => row.requirement_id)).toEqual(['req-7f3a']);
  });

  it('shows a child under its parent only when the parent is expanded', async () => {
    listRequirements.mockResolvedValue({
      items: [
        listRow('p'),
        listRow('k', { parent_requirement_id: 'p' }),
        listRow('o', { parent_requirement_id: 'gone' }),
      ],
      next_cursor: null,
    });
    const { store } = await mount();
    expect(store.treeRows().map((entry) => entry.row.requirement_id)).toEqual(['p', 'o']);
    expect(store.treeRows().find((entry) => entry.row.requirement_id === 'o')?.parentLoaded).toBe(
      false,
    );
    store.toggleExpanded('p');
    expect(store.treeRows().map((entry) => [entry.row.requirement_id, entry.depth])).toEqual([
      ['p', 0],
      ['k', 1],
      ['o', 0],
    ]);
    store.toggleExpanded('p');
    expect(store.treeRows()).toHaveLength(2);
  });
});
