import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import { NarrowMutationPolicy } from '../../shared/ui/narrow';
import { AuthoringDataService } from './authoring-data.service';
import { nodeOrderTag } from './authoring-order-tag';
import { AuthoringTreeWriteStore, type TreeEdit } from './authoring-tree-write.store';
import { CHECKOUT, fakeTreeData, PAYMENTS, refusal, REFUNDS } from './authoring-tree-write.testing';
import { AuthoringStore } from './authoring.store';

describe('AuthoringTreeWriteStore', () => {
  let data: ReturnType<typeof fakeTreeData>;

  async function setup() {
    data = fakeTreeData([PAYMENTS, CHECKOUT, REFUNDS]);
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        AuthoringStore,
        AuthoringTreeWriteStore,
        { provide: AuthoringDataService, useValue: data },
        { provide: NarrowMutationPolicy, useValue: { allowsMutation: () => true } },
      ],
    });
    const tree = TestBed.inject(AuthoringStore);
    await tree.init('project');
    await tree.expand(PAYMENTS.node_id);
    data.listTree.mockClear();
    return TestBed.inject(AuthoringTreeWriteStore);
  }

  const create: TreeEdit = { type: 'create', parent: PAYMENTS };
  const rename: TreeEdit = { type: 'rename', nodeId: CHECKOUT.node_id };
  const remove: TreeEdit = { type: 'delete', nodeId: CHECKOUT.node_id };

  it('creates a child of the right kind and re-reads its level', async () => {
    const writes = await setup();
    writes.open(create);

    const change = await writes.submit(['Wallet']);

    expect(change).toEqual({
      type: 'created',
      nodeId: 'created-node',
      parentId: PAYMENTS.node_id,
      title: 'Wallet',
    });
    expect(data.nodes.create).toHaveBeenCalledWith(
      'project',
      { kind: 'feature', title: 'Wallet', parent_id: PAYMENTS.node_id },
      expect.any(String),
    );
    expect(data.listTree).toHaveBeenCalledWith(
      'project',
      { parentId: PAYMENTS.node_id },
      expect.anything(),
    );
  });

  it('renames and deletes under the version the row was read with', async () => {
    const writes = await setup();
    writes.open(rename);
    await writes.submit(['Basket']);
    writes.close();
    writes.open(remove);
    const removed = await writes.submit([]);

    expect(data.nodes.update).toHaveBeenCalledWith(
      'project',
      CHECKOUT.node_id,
      { title: 'Basket' },
      CHECKOUT.version,
      expect.any(String),
    );
    expect(data.nodes.remove).toHaveBeenCalledWith(
      'project',
      CHECKOUT.node_id,
      CHECKOUT.version,
      expect.any(String),
    );
    expect(removed).toEqual({ type: 'deleted', parentId: PAYMENTS.node_id, title: 'Checkout' });
  });

  it('sends the whole level in its new order with the tag of the order it saw', async () => {
    const writes = await setup();

    const change = await writes.move(REFUNDS.node_id, -1);

    expect(data.nodes.reorder).toHaveBeenCalledWith(
      'project',
      REFUNDS.node_id,
      [REFUNDS.node_id, CHECKOUT.node_id],
      await nodeOrderTag([CHECKOUT, REFUNDS]),
      expect.any(String),
    );
    expect(change).toMatchObject({ type: 'moved', position: 1, count: 2 });
  });

  it('loads every page of a level before it builds the order', async () => {
    const writes = await setup();
    const read = data.listTree.getMockImplementation();
    data.listTree.mockImplementation((project, query, signal) => {
      if (query.parentId !== PAYMENTS.node_id) return read!(project, query, signal);
      return Promise.resolve(
        query.cursor === 'more'
          ? { items: [REFUNDS], next_cursor: null }
          : { items: [CHECKOUT], next_cursor: 'more' },
      );
    });
    await TestBed.inject(AuthoringStore).reloadChildren(PAYMENTS.node_id);

    await writes.move(CHECKOUT.node_id, 1);

    expect(data.nodes.reorder.mock.calls[0]?.[2]).toEqual([REFUNDS.node_id, CHECKOUT.node_id]);
  });

  const refusals = [
    { name: '403', error: refusal('forbidden', 403), reread: false },
    { name: '409', error: refusal('conflict', 409, 'node_has_children'), reread: true },
    { name: '412', error: refusal('precondition_failed', 412, 'stale'), reread: true },
    { name: '422', error: refusal('validation', 422, 'depth_exceeded'), reread: false },
    { name: '429', error: refusal('rate_limited', 429, undefined, 30), reread: false },
    { name: 'network', error: refusal('network', 0), reread: false },
  ];
  const operations = [
    { name: 'create', edit: create, names: ['Wallet'], call: 'create' },
    { name: 'rename', edit: rename, names: ['Basket'], call: 'update' },
    { name: 'delete', edit: remove, names: [], call: 'remove' },
  ] as const;

  describe.each(operations)('$name', ({ edit, names, call }) => {
    it.each(refusals)(
      'keeps the dialog open on $name and never resends by itself',
      async ({ error, reread }) => {
        const writes = await setup();
        data.nodes[call].mockRejectedValueOnce(error);
        writes.open(edit);

        expect(await writes.submit(names)).toBeNull();

        expect(writes.activeFailure()).toBe(error.error);
        expect(writes.activeEdit()).toEqual(edit);
        expect(writes.busy()).toBe(false);
        expect(data.nodes[call]).toHaveBeenCalledTimes(1);
        expect(data.listTree.mock.calls.length > 0).toBe(reread);
      },
    );
  });

  it.each(refusals)('reports a move refused with $name', async ({ error }) => {
    const writes = await setup();
    data.nodes.reorder.mockRejectedValueOnce(error);

    expect(await writes.move(REFUNDS.node_id, -1)).toBeNull();

    expect(writes.activeFailure()).toBe(error.error);
    expect(data.nodes.reorder).toHaveBeenCalledTimes(1);
  });

  it('sends nothing while a 429 wait is running', async () => {
    const writes = await setup();
    data.nodes.create.mockRejectedValueOnce(refusal('rate_limited', 429, undefined, 30));
    writes.open(create);
    await writes.submit(['Wallet']);

    expect(await writes.submit(['Wallet'])).toBeNull();

    expect(writes.retryReady()).toBe(false);
    expect(data.nodes.create).toHaveBeenCalledTimes(1);
  });

  it('keeps the made module when the first feature fails and then adds only the feature', async () => {
    const writes = await setup();
    data.nodes.create
      .mockResolvedValueOnce({ node_id: 'module-made', version: 1 })
      .mockRejectedValueOnce(refusal('network', 0));
    writes.open({ type: 'first' });

    await writes.submit(['Accounts', 'Sign in']);
    const change = await writes.submit(['Accounts', 'Sign in']);

    expect(data.nodes.create.mock.calls.map((made: unknown[]) => made[1])).toEqual([
      { kind: 'module', title: 'Accounts' },
      { kind: 'feature', title: 'Sign in', parent_id: 'module-made' },
      { kind: 'feature', title: 'Sign in', parent_id: 'module-made' },
    ]);
    // The repeat of the same feature request replays under one key.
    expect(data.nodes.create.mock.calls[2]?.[2]).toBe(data.nodes.create.mock.calls[1]?.[2]);
    expect(change).toMatchObject({ type: 'created', parentId: 'module-made' });
  });
});
