import { HttpHeaders, HttpRequest } from '@angular/common/http';
import type { AuthoringChangePageResponse, AuthoringVersionListResponse } from '@evidgate/sdk';
import { AuthoringPendingFixtureScenario } from './fixture-authoring-pending';
import { FIXTURE_CATALOG_AUTHORING_PENDING_ROWS } from './fixture-catalog-authoring-pending-rows';
import { declaredResponseHeaderNames, VALIDATOR } from './fixture-contract.support';
import listFixture from '../../../../../../fixtures/web-api/authoring-pending-list/input.json';

describe('authoring pending fixture contract pins', () => {
  for (const row of FIXTURE_CATALOG_AUTHORING_PENDING_ROWS) {
    it(`validates ${row.name} against its declared operation and status`, () => {
      const document = row.document;
      expect(
        VALIDATOR.validateResponse(document.operation_id, document.status, document.body).errors,
      ).toEqual([]);
      const declared = declaredResponseHeaderNames(document.operation_id, document.status).map(
        (name) => name.toLowerCase(),
      );
      expect(
        Object.keys(document.headers).filter((name) => !declared.includes(name.toLowerCase())),
      ).toEqual([]);
    });
  }

  it('pins the batch ETag on the selection read and the row version on the queue answer', () => {
    const etagOf = (name: string) =>
      FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find((row) => row.name === name)?.document.headers[
        'ETag'
      ];
    expect(etagOf('authoring-pending-selection')).toBe('"batch-7"');
    expect(etagOf('authoring-pending-queue')).toBe('"5"');
    for (const row of FIXTURE_CATALOG_AUTHORING_PENDING_ROWS) {
      if (row.name === 'authoring-pending-selection' || row.name === 'authoring-pending-queue')
        continue;
      expect(row.document.headers['ETag']).toBeUndefined();
    }
  });

  it('carries a valid selection staleness flag and a comment row without one', () => {
    const selection = FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find(
      (row) => row.name === 'authoring-pending-selection',
    );
    const body = selection?.document.body as
      { items?: readonly Record<string, unknown>[] } | undefined;
    expect(body?.items?.some((item) => item['stale'] === true)).toBe(true);
    expect(body?.items?.some((item) => item['stale'] === false)).toBe(true);

    const list = FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find(
      (row) => row.name === 'authoring-pending-list',
    );
    const listBody = list?.document.body as
      { items?: readonly Record<string, unknown>[] } | undefined;
    expect(listBody?.items?.every((item) => item['stale'] === undefined)).toBe(true);
  });
  it('keeps affected targets disjoint across the executable structural specimens', () => {
    const affected = new Set<string>();
    const structural = listFixture.body.items.filter((row) => row.change_type !== 'comment');
    expect(structural).toHaveLength(3);
    for (const row of structural) {
      const ids =
        row.change_type === 'merge' ? (row.payload.source_item_ids ?? []) : [row.target_id];
      expect(ids.length).toBeGreaterThan(0);
      for (const id of ids) {
        expect(affected.has(id)).toBe(false);
        affected.add(id);
      }
    }
  });

  it('keeps a comment-only receipt with an empty versions array', () => {
    const receipt = FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find(
      (row) => row.name === 'authoring-pending-apply-comment-only',
    );
    const body = receipt?.document.body as { versions?: readonly unknown[] } | undefined;
    expect(body?.versions).toEqual([]);
  });

  it('names the supplied 412 pointers and keeps the error retryable flag required', () => {
    const conflict = FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find(
      (row) => row.name === 'authoring-pending-apply-conflict',
    );
    const body = conflict?.document.body as
      { error?: { retryable?: boolean; details?: readonly { reason?: string }[] } } | undefined;
    expect(body?.error?.details?.map((detail) => detail.reason)).toEqual([
      'target_changed',
      'batch_stale',
    ]);
    expect(
      VALIDATOR.validateResponse('applyAuthoringChanges', 412, {
        error: { ...body?.error, retryable: undefined },
      }).errors.length,
    ).toBeGreaterThan(0);
  });

  it('rejects a pending row whose ids are not UUIDs and a stale flag of the wrong type', () => {
    const list = FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find(
      (row) => row.name === 'authoring-pending-list',
    );
    const body = list?.document.body as
      { items: readonly Record<string, unknown>[]; next_cursor: string | null } | undefined;
    const [first] = body?.items ?? [];
    expect(
      VALIDATOR.validateResponse('listAuthoringChanges', 200, {
        items: [{ ...first, change_id: 'not-a-uuid' }],
        next_cursor: null,
      }).errors.length,
    ).toBeGreaterThan(0);
    expect(
      VALIDATOR.validateResponse('listAuthoringChanges', 200, {
        items: [{ ...first, stale: 'yes' }],
        next_cursor: null,
      }).errors.length,
    ).toBeGreaterThan(0);
  });
  it('carries quota_exceeded only in the quota error code, without a details reason', () => {
    const quota = FIXTURE_CATALOG_AUTHORING_PENDING_ROWS.find(
      (row) => row.name === 'authoring-pending-queue-quota',
    )?.document.body as { error: { code: string; details?: readonly unknown[] } };
    expect(quota.error.code).toBe('quota_exceeded');
    expect(quota.error.details).toBeUndefined();
  });
});

describe('AuthoringPendingFixtureScenario', () => {
  const project = '018f0000-0000-7000-8000-000000000001';
  const path = `/projects/${project}/authoring/changes`;
  const ids = ['018f0000-0000-7000-8000-00000000cd01', '018f0000-0000-7000-8000-00000000cd02'];
  const variant = () => 'ok';
  it('reads the exact selected rows with an ETag and applies one delete version only once', () => {
    const scenario = new AuthoringPendingFixtureScenario();
    const selection = scenario.entry(
      new HttpRequest('GET', path + '?ids=' + ids.join(',')),
      path,
      variant,
    );
    expect(selection?.document.headers['ETag']).toBe('"batch-7"');
    const page = selection?.document.body as { items: readonly { change_id: string }[] };
    expect(page.items.map((row) => row.change_id)).toEqual(ids);
    const request = new HttpRequest(
      'POST',
      path + ':apply',
      { change_ids: ids },
      {
        headers: new HttpHeaders({ 'If-Match': '"batch-7"', 'Idempotency-Key': 'one-intent' }),
      },
    );
    const first = scenario.entry(request, path + ':apply', variant);
    expect(
      VALIDATOR.validateResponse('applyAuthoringChanges', 200, first?.document.body).errors,
    ).toEqual([]);
    const receipt = first?.document.body as {
      versions: readonly unknown[];
      applied_change_ids: readonly string[];
    };
    expect(receipt.versions).toHaveLength(1);
    expect(receipt.applied_change_ids).toEqual(ids);
    expect(scenario.entry(request, path + ':apply', variant)?.document.body).toEqual(
      first?.document.body,
    );
    const remaining = scenario.entry(new HttpRequest('GET', path), path, variant)?.document
      .body as { items: readonly { change_id: string }[] };
    expect(remaining.items.map((row) => row.change_id)).not.toEqual(expect.arrayContaining(ids));
  });
  it('answers the applied history only for the project that has one', () => {
    const scenario = new AuthoringPendingFixtureScenario();
    const history = (projectId: string) => {
      const target = `/projects/${projectId}/authoring/versions`;
      const read = new HttpRequest('GET', 'https://fixture.invalid/v1' + target + '?limit=50');
      // The entry's body is the version list the scenario itself wrote.
      const page = scenario.entry(read, target, variant)?.document
        .body as AuthoringVersionListResponse;
      return page.items.length;
    };
    expect(history('018f0000-0000-7000-8000-000000000011')).toBe(3);
    expect(history('018f0000-0000-7000-8000-000000000012')).toBe(0);
  });

  it('narrows the queue to the exact target id and the pending state', () => {
    const scenario = new AuthoringPendingFixtureScenario();
    const items = (query: string) => {
      const body = scenario.entry(new HttpRequest('GET', path + query), path, variant)?.document
        .body;
      if (!body) throw new Error(`Expected a queue page for "${query}"`);
      return (body as AuthoringChangePageResponse).items;
    };
    const firstTarget = items('?state=pending&target_id=018f0000-0000-7000-8000-00000000ab01');
    expect(firstTarget.map((row) => row.change_id)).toEqual([
      '018f0000-0000-7000-8000-00000000cd01',
      '018f0000-0000-7000-8000-00000000cd03',
    ]);
    expect(firstTarget.map((row) => row.target_id)).toEqual([
      '018f0000-0000-7000-8000-00000000ab01',
      '018f0000-0000-7000-8000-00000000ab01',
    ]);
    expect(items('?state=pending&target_id=018f0000-0000-7000-8000-00000000ab0')).toEqual([]);
    expect(items('?state=applied&target_id=018f0000-0000-7000-8000-00000000ab01')).toEqual([]);
    expect(items('?state=pending')).toHaveLength(4);
    expect(items('')).toHaveLength(4);
  });
  it('returns a 412 without changing any queued row', () => {
    const scenario = new AuthoringPendingFixtureScenario();
    const before = scenario.entry(new HttpRequest('GET', path), path, variant)?.document.body;
    const refusal = scenario.entry(
      new HttpRequest('POST', path + ':apply', { change_ids: ids }),
      path + ':apply',
      (operation) => (operation === 'applyAuthoringChanges' ? 'stale' : 'ok'),
    );
    expect(refusal?.document.status).toBe(412);
    expect(scenario.entry(new HttpRequest('GET', path), path, variant)?.document.body).toEqual(
      before,
    );
  });
  it('queues a split and applies it with a merge, answering the lineage of both', () => {
    const scenario = new AuthoringPendingFixtureScenario();
    const split = scenario.entry(
      new HttpRequest('POST', path, {
        target_kind: 'checklist_item',
        target_id: '018f0000-0000-7000-8000-00000000ab05',
        change_type: 'split',
        payload: { new_items: [{ title: 'One' }, { title: 'Two' }] },
      }),
      path,
      variant,
    );
    const queued = split?.document.body as { change_id: string };
    expect(
      VALIDATOR.validateResponse('queueAuthoringChange', 201, split?.document.body).errors,
    ).toEqual([]);
    const applied = scenario.entry(
      new HttpRequest(
        'POST',
        path + ':apply',
        { change_ids: ['018f0000-0000-7000-8000-00000000cd03', queued.change_id] },
        { headers: new HttpHeaders({ 'If-Match': '"batch-7"', 'Idempotency-Key': 'lineage' }) },
      ),
      path + ':apply',
      variant,
    );
    expect(
      VALIDATOR.validateResponse('applyAuthoringChanges', 200, applied?.document.body).errors,
    ).toEqual([]);
    const receipt = applied?.document.body as { lineage: readonly { relation: string }[] };
    expect(receipt.lineage.map((entry) => entry.relation)).toEqual([
      'merged_into',
      'split_from',
      'split_from',
    ]);
  });
});
