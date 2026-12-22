import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { AuthoringDataService } from '../authoring-data.service';
import { deferred, node, requirement } from './report-builder.testing';
import { ReportPickerStore, ROOT_BRANCH } from './report-picker.store';

type NodePage = Awaited<ReturnType<AuthoringDataService['listTree']>>;
type RequirementPage = Awaited<ReturnType<RequirementsDataService['listRequirements']>>;

describe('ReportPickerStore reload', () => {
  function setup() {
    const listTree = vi.fn<AuthoringDataService['listTree']>();
    const listRequirements = vi.fn<RequirementsDataService['listRequirements']>();
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ReportPickerStore,
        { provide: AuthoringDataService, useValue: { listTree } },
        { provide: RequirementsDataService, useValue: { listRequirements } },
      ],
    });
    const store = TestBed.inject(ReportPickerStore);
    store.open('p1');
    return { store, listTree, listRequirements };
  }
  const settle = () => new Promise<void>((done) => setTimeout(done));

  it('keeps a pending requirements read when the feature nodes are reloaded', async () => {
    const { store, listTree, listRequirements } = setup();
    const answer = deferred<RequirementPage>();
    listRequirements.mockReturnValueOnce(answer.promise);
    listTree.mockResolvedValue({ items: [], next_cursor: null });
    store.ensure('requirements');
    store.reload('feature_nodes');
    answer.resolve({ items: [requirement('q1')], next_cursor: null });
    await settle();

    expect(store.requirementsStatus()).toBe('ready');
    expect(store.requirements().rows).toHaveLength(1);
  });

  it('keeps a pending feature-node read when the requirements are reloaded', async () => {
    const { store, listTree, listRequirements } = setup();
    const answer = deferred<NodePage>();
    listTree.mockReturnValueOnce(answer.promise);
    listRequirements.mockResolvedValue({ items: [], next_cursor: null });
    store.ensure('feature_nodes');
    store.reload('requirements');
    answer.resolve({ items: [node('n1')], next_cursor: null });
    await settle();

    expect(store.branches()[ROOT_BRANCH]?.status).toBe('ready');
  });

  it('drops a later page still in flight when the requirements are reloaded', async () => {
    const { store, listRequirements } = setup();
    const later = deferred<RequirementPage>();
    listRequirements
      .mockResolvedValueOnce({ items: [requirement('old')], next_cursor: 'c1' })
      .mockReturnValueOnce(later.promise)
      .mockResolvedValueOnce({ items: [requirement('new')], next_cursor: null });
    await store.loadRequirements();
    void store.moreRequirements();
    store.reload('requirements');
    await settle();
    later.resolve({ items: [requirement('older')], next_cursor: null });
    await settle();

    expect(store.requirements().rows.map((row) => row.requirement_id)).toEqual(['new']);
    expect(store.loadingMore()).toBe(false);
  });
});
