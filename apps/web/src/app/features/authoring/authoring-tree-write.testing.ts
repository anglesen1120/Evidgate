import { ComponentHarness } from '@angular/cdk/testing';
import type { AuthoringTreeResponse, NodeDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ApiRequestError, type ApiErrorKind } from '../../core/http/api-error';
import { apiError } from '../../shared/testing/http-data.testing';
import type { AuthoringDataService } from './authoring-data.service';

export const PAYMENTS: NodeDto = {
  node_id: '018f0000-0000-7000-8000-000000000201',
  parent_id: null,
  kind: 'module',
  title: 'Payments',
  position: 0,
  version: 3,
  child_count: 2,
  item_count: 0,
};
export const CHECKOUT: NodeDto = {
  ...PAYMENTS,
  node_id: '018f0000-0000-7000-8000-000000000202',
  parent_id: PAYMENTS.node_id,
  kind: 'feature',
  title: 'Checkout',
  version: 5,
  child_count: 0,
};
export const REFUNDS: NodeDto = {
  ...CHECKOUT,
  node_id: '018f0000-0000-7000-8000-000000000203',
  title: 'Refunds',
  position: 1,
  version: 2,
};

/** The refusal of one write, with the server's reason when the status carries one. */
export function refusal(
  kind: ApiErrorKind,
  status: number,
  reason?: string,
  retryAfterSeconds: number | null = null,
): ApiRequestError {
  return new ApiRequestError({
    ...apiError(kind, status).error,
    retryable: kind === 'network' || kind === 'rate_limited',
    details: reason === undefined ? [] : [{ path: '/parent_id', reason }],
    retryAfterSeconds,
  });
}

/** The tree the fake data layer reads; a write changes nothing unless a spec edits `nodes`. */
export function fakeTreeData(seed: readonly NodeDto[]) {
  const rows = [...seed];
  const children = (parentId: string | null) => rows.filter((row) => row.parent_id === parentId);
  const listTree = vi.fn<AuthoringDataService['listTree']>((_project, read) => {
    const node = rows.find((row) => row.node_id === read.nodeId);
    const answer: AuthoringTreeResponse = {
      items: children(node?.node_id ?? read.parentId ?? null),
      next_cursor: null,
      ...(node ? { node, path: [] } : {}),
    };
    return Promise.resolve(answer);
  });
  return {
    rows,
    listTree,
    listManualCases: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
    listChecklistItems: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
    nodes: {
      create: vi.fn().mockResolvedValue({ node_id: 'created-node', version: 1 }),
      update: vi.fn().mockResolvedValue({ version: 9, changed: true }),
      remove: vi.fn().mockResolvedValue(undefined),
      reorder: vi.fn().mockResolvedValue({ changed: true }),
    },
  };
}

/** The open tree dialog; it renders in an overlay, so load it from the document root. */
export class TreeWriteDialogHarness extends ComponentHarness {
  static hostSelector = '[data-tree-write-form]';
  private readonly inputs = this.locatorForAll('input');
  readonly submit = this.locatorFor('[data-tree-write-submit]');
  readonly cancel = this.locatorFor('button[type="button"]');
  readonly failure = this.locatorForOptional('[data-tree-write-failure]');

  async type(field: number, value: string): Promise<void> {
    const input = (await this.inputs())[field];
    if (!input) throw new Error(`The dialog has no field ${field}`);
    await input.clear();
    await input.sendKeys(value);
  }

  async fieldCount(): Promise<number> {
    return (await this.inputs()).length;
  }

  async text(): Promise<string> {
    return (await this.host()).text();
  }
}
