import type { AuthoringChangeListItem } from '@evidgate/sdk';

import { ApiRequestError } from '../../../core/http/api-error';
import {
  PROJECT,
  DELETE_ID,
  MERGE_ID,
  SPLIT_ID,
  TARGET_ID,
  OTHER_TARGET,
  change,
  failure,
  RECEIPT,
  pendingStoreHarness,
} from './pending-changes.store.testing';

const CASE_ID = '018f0000-0000-7000-8000-00000000ca5e';

describe('PendingChangesStore merge, split and batch reason', () => {
  const { listPending, selection, apply, queue, store } = pendingStoreHarness();

  function queueRows(...rows: AuthoringChangeListItem[]): void {
    listPending.mockResolvedValue({ items: rows, next_cursor: null });
    selection.mockResolvedValue({ items: rows, batchEtag: '"batch-1"' });
  }

  it('sends the batch reason and keeps it on a replay of the same request', async () => {
    await store().init(PROJECT);
    store().setReason('Agreed in review');
    apply.mockRejectedValueOnce(new ApiRequestError(failure('unavailable', 503)));
    await store().apply();
    store().setReason('Changed after sending');
    await store().apply();
    expect(apply.mock.calls.map((call) => call[5])).toEqual([
      'Agreed in review',
      'Agreed in review',
    ]);
    expect(apply.mock.calls[1]?.[3]).toBe(apply.mock.calls[0]?.[3]);
  });

  it('leaves a blank reason out of the apply', async () => {
    await store().init(PROJECT);
    store().setReason('   ');
    await store().apply();
    expect(apply.mock.calls[0]?.[5]).toBeUndefined();
  });

  it('blocks a reason past 500 characters before anything is sent', async () => {
    await store().init(PROJECT);
    store().setReason('a'.repeat(501));
    expect(store().applyBlockedReason()).not.toBeNull();
    await store().apply();
    expect(apply).not.toHaveBeenCalled();
    store().setReason('a'.repeat(500));
    expect(store().applyBlockedReason()).toBeNull();
  });

  it('keeps the queue and reason when the server refuses the reason, until it is edited', async () => {
    await store().init(PROJECT);
    store().setReason('token abc');
    apply.mockRejectedValue(
      new ApiRequestError(
        failure('validation', 422, {
          details: [{ path: '/reason', reason: 'secret_value_detected' }],
        }),
      ),
    );
    await store().apply();
    expect(store().rows()).toHaveLength(1);
    expect(store().localReason()).toBe('token abc');
    expect(store().applyError()?.details[0]?.path).toBe('/reason');
    expect(store().applyRequest()).toBeNull();
    store().setReason('token removed');
    expect(store().applyError()).toBeNull();
  });

  it('shows a 422 and a 409 refusal on the change each one names', async () => {
    queueRows(change(DELETE_ID, 'delete'), change(SPLIT_ID, 'split'));
    apply.mockRejectedValueOnce(
      new ApiRequestError(
        failure('validation', 422, {
          details: [{ path: '/change_ids/1', reason: 'payload_invalid' }],
        }),
      ),
    );
    await store().init(PROJECT);
    await store().apply();
    expect([...store().blockReasons()].filter(([, reason]) => reason !== null)).toEqual([
      [SPLIT_ID, expect.stringContaining('queue it again')],
    ]);
    expect(store().rows()).toHaveLength(2);

    apply.mockRejectedValueOnce(
      new ApiRequestError(
        failure('conflict', 409, { details: [{ path: TARGET_ID, reason: 'item_has_cases' }] }),
      ),
    );
    await store().apply();
    expect(store().blockReasons().get(DELETE_ID)).toContain('live cases');
    expect(store().applyBlockedReason()).toBeNull();
  });

  it('keeps the queue unchanged on a 412 for a merge and marks no change refused', async () => {
    queueRows(change(MERGE_ID, 'merge'));
    apply.mockRejectedValue(
      new ApiRequestError(
        failure('precondition_failed', 412, {
          details: [{ path: OTHER_TARGET, reason: 'target_changed' }],
        }),
      ),
    );
    await store().init(PROJECT);
    await store().apply();
    expect(store().conflict()?.pointers).toEqual([
      { path: OTHER_TARGET, reason: 'target_changed' },
    ]);
    expect(
      store()
        .rows()
        .map((row) => row.change_id),
    ).toEqual([MERGE_ID]);
    expect(store().selectedIds()).toEqual([MERGE_ID]);
    expect(store().applyRefused()).toEqual({});
  });

  it('returns the lineage of an applied split in the receipt', async () => {
    const lineage = [
      { from_item_id: TARGET_ID, to_item_id: OTHER_TARGET, relation: 'split_from' as const },
    ];
    queueRows(change(SPLIT_ID, 'split'));
    apply.mockResolvedValue({ ...RECEIPT, applied_change_ids: [SPLIT_ID], lineage });
    await store().init(PROJECT);
    await store().apply();
    expect(store().receipt()?.lineage).toEqual(lineage);
    expect(store().rows()).toEqual([]);
  });

  it('queues a merge on the survivor and a split on the original with the change reason', async () => {
    await store().init(PROJECT);
    await store().queueMerge(OTHER_TARGET, [TARGET_ID, OTHER_TARGET], 'Same behaviour');
    const items = [{ title: 'Card' }, { title: 'Wallet', priority: 'high' as const }];
    await store().queueSplit(TARGET_ID, { items, moves: [{ caseId: CASE_ID, itemIndex: 1 }] });
    expect(queue.mock.calls.map((call) => call[1])).toEqual([
      {
        target_kind: 'checklist_item',
        target_id: OTHER_TARGET,
        change_type: 'merge',
        payload: {
          source_item_ids: [TARGET_ID, OTHER_TARGET],
          survivor_item_id: OTHER_TARGET,
        },
        reason: 'Same behaviour',
      },
      {
        target_kind: 'checklist_item',
        target_id: TARGET_ID,
        change_type: 'split',
        payload: { new_items: items, case_assignments: [{ case_id: CASE_ID, item_index: 1 }] },
      },
    ]);
  });
});
