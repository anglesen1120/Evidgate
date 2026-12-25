import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import runList250 from '../../../../../../fixtures/web-api/run-list-250/input.json';
import fullPage from '../../../../../../fixtures/web-api/run-list-page-1-full/input.json';
import lastPage from '../../../../../../fixtures/web-api/run-list-page-2/input.json';
import runList from '../../../../../../fixtures/web-api/run-list/input.json';
import { AuditDataService } from '../data/audit-data.service';
import { RunsDataService } from '../data/runs-data.service';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { provideFixtureBackend } from './fixture-backend';
import { FixtureToggles } from './fixture-toggles';

describe('Fixture cursor paging through the generated SDK', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideApi(`${location.origin}${API_BASE_PATH}`),
        provideFixtureBackend(),
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  it.each([20, 50, 100])('serves the 250-run fixture in requested pages of %s', async (limit) => {
    TestBed.inject(FixtureToggles).setVariant('listRuns', '250-rows');
    const service = TestBed.inject(RunsDataService);
    const first = await service.list('p-1', { limit });
    expect(first.items).toEqual(runList250.body.items.slice(0, limit));
    expect(first.next_cursor).toEqual(expect.any(String));
    if (!first.next_cursor) throw new Error('Expected continuation');
    const next = await service.list('p-1', { limit, cursor: first.next_cursor });
    expect(next.items).toEqual(runList250.body.items.slice(limit, limit * 2));
    expect(await service.list('p-1', { limit })).toEqual(first);
  });

  for (const operation of ['listRuns', 'listAudit'] as const) {
    const list = (limit: number, cursor?: string) =>
      operation === 'listRuns'
        ? TestBed.inject(RunsDataService).list('p-1', { limit, ...(cursor ? { cursor } : {}) })
        : TestBed.inject(AuditDataService).list('o-1', { limit }, cursor);

    it(`${operation} serves 20 then 13 rows and terminates`, async () => {
      TestBed.inject(FixtureToggles).setVariant(operation, 'paging-33');
      const first = await list(20);
      expect(first.items).toHaveLength(20);
      if (!first.next_cursor) throw new Error('Expected continuation');
      const last = await list(20, first.next_cursor);
      expect(last.items).toHaveLength(13);
      expect(last.next_cursor).toBeNull();
      expect(await list(20)).toEqual(first);
      expect((await list(50)).items).toHaveLength(33);
      expect((await list(100)).next_cursor).toBeNull();
      await expect(list(20, 'not-a-fixture-cursor')).rejects.toBeDefined();
      await expect(list(20, 'fixture-page.' + btoa('{}'))).rejects.toMatchObject({
        error: { status: 400 },
      });
      await expect(list(20, 'fixture-page.' + 'x'.repeat(513))).rejects.toMatchObject({
        error: { status: 400 },
      });
    });

    it(`${operation} fails the later page once, then serves that same cursor`, async () => {
      TestBed.inject(FixtureToggles).setVariant(operation, 'paging-33-retry');
      const first = await list(20);
      if (!first.next_cursor) throw new Error('Expected continuation');
      await expect(list(20, first.next_cursor)).rejects.toMatchObject({
        error: { kind: 'unavailable' },
      });
      const retried = await list(20, first.next_cursor);
      expect(retried.items).toHaveLength(13);
      expect(retried.next_cursor).toBeNull();
      expect((await list(20)).items).toEqual(first.items);
    });
  }

  it('filters run decisions before sizing pages and never changes a refusal into success', async () => {
    const toggles = TestBed.inject(FixtureToggles);
    const service = TestBed.inject(RunsDataService);
    toggles.setVariant('listRuns', '250-rows');
    const page = await service.list('p-1', { limit: 20, decision: 'pending' });
    const expected = runList250.body.items.filter((row) => row.decision === null);
    expect(page.items).toEqual(expected.slice(0, 20));
    toggles.setVariant('listRuns', 'forbidden');
    await expect(service.list('p-1', { limit: 20, decision: 'pending' })).rejects.toMatchObject({
      error: { kind: 'forbidden' },
    });
  });

  it.each(['250-rows', 'paging-33', 'runs'])(
    'filters exact SDK State before pagination for the %s variant',
    async (variant) => {
      TestBed.inject(FixtureToggles).setVariant('listRuns', variant);
      const service = TestBed.inject(RunsDataService);
      const source =
        variant === 'runs'
          ? runList.body.items
          : variant === 'paging-33'
            ? runList250.body.items.slice(0, 33)
            : runList250.body.items;
      for (const state of [
        'created',
        'queued',
        'running',
        'collecting',
        'complete',
        'incomplete',
        'canceled',
      ] as const) {
        const expected = source.filter((row) => row.state === state);
        const first = await service.list('p-1', { limit: 20, state });
        expect(first.items).toEqual(expected.slice(0, 20));
        if (expected.length <= 20) {
          expect(first.next_cursor).toBeNull();
          continue;
        }
        if (!first.next_cursor) throw new Error('Filtered rows require continuation');
        const next = await service.list('p-1', { limit: 20, state, cursor: first.next_cursor });
        expect(next.items).toEqual(expected.slice(20, 40));
        expect(await service.list('p-1', { limit: 20, state })).toEqual(first);
      }
    },
  );

  it('AND-combines State and decision in the default run fixture without changing refusals', async () => {
    const toggles = TestBed.inject(FixtureToggles);
    const service = TestBed.inject(RunsDataService);
    toggles.setVariant('listRuns', 'runs');
    const matching = await service.list('p-1', {
      limit: 20,
      state: 'complete',
      decision: 'fail',
    });
    expect(matching.items).toEqual(
      runList.body.items.filter((row) => row.state === 'complete' && row.decision === 'FAIL'),
    );
    expect(matching.items).toHaveLength(1);
    expect(matching.next_cursor).toBeNull();
    expect(
      (await service.list('p-1', { limit: 20, state: 'running', decision: 'fail' })).items,
    ).toEqual([]);
    toggles.setVariant('listRuns', 'forbidden');
    await expect(
      service.list('p-1', { limit: 20, state: 'complete', decision: 'fail' }),
    ).rejects.toMatchObject({ error: { kind: 'forbidden' } });
  });

  it('filters runs by evidence completeness and recorded rerun scope', async () => {
    TestBed.inject(FixtureToggles).setVariant('listRuns', 'runs');
    const service = TestBed.inject(RunsDataService);
    const incomplete = await service.list('p-1', { limit: 20, completeness: 'incomplete' });
    const expected = runList.body.items.filter((row) => row.completeness === 'incomplete');
    expect(expected.length).toBeGreaterThan(0);
    expect(expected.length).toBeLessThan(runList.body.items.length);
    expect(incomplete.items).toEqual(expected);
    expect((await service.list('p-1', { limit: 20, rerun_scope: 'failed_subset' })).items).toEqual(
      runList.body.items.filter(
        (row) => (row as { rerun_scope?: string }).rerun_scope === 'failed_subset',
      ),
    );
  });

  it('filters the SDK ref_name by exact equality before paging', async () => {
    TestBed.inject(FixtureToggles).setVariant('listRuns', 'paging-33');
    const service = TestBed.inject(RunsDataService);
    const page = await service.list('p-1', { limit: 20, ref_name: 'feature/batch-000' });
    expect(page.items.map((row) => row.run_id)).toEqual(['018f0000-0000-7000-8000-000000002000']);
    expect(page.items[0]?.ref?.name).toBe('feature/batch-000');
    expect(page.next_cursor).toBeNull();
  });

  it.each(['feature/batch-00', 'batch-000', 'FEATURE/batch-000', 'missing-reference'])(
    'returns no runs for the nonmatching SDK ref_name %s',
    async (ref_name) => {
      TestBed.inject(FixtureToggles).setVariant('listRuns', 'paging-33');
      const service = TestBed.inject(RunsDataService);
      const matching = await service.list('p-1', { limit: 20, ref_name: 'feature/batch-000' });
      expect(matching.items.map((row) => row.run_id)).toEqual([
        '018f0000-0000-7000-8000-000000002000',
      ]);
      const nonmatching = await service.list('p-1', { limit: 20, ref_name });
      expect(nonmatching.items).toEqual([]);
      expect(nonmatching.next_cursor).toBeNull();
    },
  );

  it('continues from a split corpus page to its original opaque continuation', async () => {
    TestBed.inject(FixtureToggles).setVariant('listRuns', 'page-1-full');
    const service = TestBed.inject(RunsDataService);
    const ids: string[] = [];
    let cursor: string | undefined;
    for (let turn = 0; turn < 4; turn++) {
      const page = await service.list('p-1', { limit: 20, ...(cursor ? { cursor } : {}) });
      expect(page.items.length).toBeLessThanOrEqual(20);
      ids.push(...page.items.map((row) => row.run_id));
      cursor = page.next_cursor ?? undefined;
      if (cursor === undefined) break;
    }
    expect(cursor).toBeUndefined();
    expect(ids).toEqual([...fullPage.body.items, ...lastPage.body.items].map((row) => row.run_id));
  });

  it('keeps computed audit filters on the SDK path before paging', async () => {
    TestBed.inject(FixtureToggles).setVariant('listAudit', 'paging-33');
    const service = TestBed.inject(AuditDataService);
    const first = await service.list('o-1', { limit: 100 });
    const action = first.items[0]?.action;
    if (!action) throw new Error('The audit specimen needs an action');
    const filtered = await service.list('o-1', { limit: 20, action });
    expect(filtered.items).toEqual(first.items.filter((row) => row.action === action).slice(0, 20));
    expect(filtered.items.length).toBeGreaterThan(0);
    expect(filtered.items.length).toBeLessThan(first.items.length);
  });
});
