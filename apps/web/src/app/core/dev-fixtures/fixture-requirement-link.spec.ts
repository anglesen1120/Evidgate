import { HttpRequest } from '@angular/common/http';
import {
  createRequirementLink,
  dismissRequirementLink,
  getRequirement,
  getRequirementCoverage,
  relinkRequirementLink,
  listChecklistItems,
  listManualCases,
  type ManualCaseListItemDto,
  type RequirementCoverageResponse,
} from '@evidgate/sdk';
import { isApiRequestError } from '../http/api-error';
import type { ApiGateway } from '../http/api-gateway';
import { AuthoringItemsFixtureScenario, CHECKLIST_ITEMS } from './fixture-authoring-items';
import { rejectionOf, setupFixtureBackend } from './fixture-backend.test-support';
import { VALIDATOR } from './fixture-contract.support';
import { requirementId } from './fixture-requirement-seed';

const PROJECT = 's713-link-project';
const ITEMS_PATH = `/projects/${PROJECT}/authoring/checklist-items`;

function linkKey(suffix: string): string {
  return `fixture-link-spec-${suffix}-0000000000000000`;
}

describe('requirement link fixtures', () => {
  let gateway: ApiGateway;

  beforeEach(() => {
    ({ gateway } = setupFixtureBackend());
  });

  it('validates every checklist-item list state against the operation schema', () => {
    const scenario = new AuthoringItemsFixtureScenario();
    for (const variant of ['ok', 'empty', 'error']) {
      const entry = scenario.entry(new HttpRequest('GET', ITEMS_PATH), variant);
      expect(
        VALIDATOR.validateResponse('listChecklistItems', entry.document.status, entry.document.body)
          .errors,
        variant,
      ).toEqual([]);
    }
  });

  it('serves active items in pages that walk the listed order once', async () => {
    const scenario = new AuthoringItemsFixtureScenario();
    const first = scenario.entry(new HttpRequest('GET', ITEMS_PATH + '?state=active&limit=2'), 'ok')
      .document.body;
    expect(first).toMatchObject({
      items: CHECKLIST_ITEMS.slice(0, 2),
      next_cursor: 'authoring-items-2',
    });
    const all = await gateway.call((client) =>
      listChecklistItems({ client, path: { p: PROJECT }, query: { state: 'active' } }),
    );
    expect(all.items).toEqual(CHECKLIST_ITEMS.filter((row) => row.state === 'active'));
  });

  it('lists no hand-written item as the output of a generation', () => {
    const scenario = new AuthoringItemsFixtureScenario();
    const url = `${ITEMS_PATH}?state=active&generation_id=${requirementId(1)}`;

    expect(scenario.entry(new HttpRequest('GET', url), 'ok').document.body).toEqual({
      items: [],
      next_cursor: null,
    });
  });

  it.each([
    ['empty', 'generation_id='],
    ['not a uuid', 'generation_id=not-a-uuid'],
    ['repeated', `generation_id=${requirementId(1)}&generation_id=${requirementId(2)}`],
  ])('refuses a %s generation_id like the route', (_what, param) => {
    const scenario = new AuthoringItemsFixtureScenario();
    const entry = scenario.entry(new HttpRequest('GET', `${ITEMS_PATH}?${param}`), 'ok');

    expect(entry.document.status).toBe(422);
    expect(entry.document.body).toMatchObject({
      error: { code: 'request_invalid', details: [{ path: '/generation_id', reason: 'invalid' }] },
    });
    expect(
      VALIDATOR.validateResponse('listChecklistItems', 422, entry.document.body).errors,
    ).toEqual([]);
  });

  it('links every listed item and coverage keeps each target', async () => {
    const page = await gateway.call((client) =>
      listChecklistItems({ client, path: { p: PROJECT }, query: { state: 'active' } }),
    );
    expect(page.items.length).toBeGreaterThan(0);
    const r = requirementId(1);
    const head = await gateway.call((client) =>
      getRequirement({ client, path: { p: PROJECT, r } }),
    );
    for (const [index, chosen] of page.items.entries()) {
      const linked = await gateway.call((client) =>
        createRequirementLink({
          client,
          path: { p: PROJECT, r },
          headers: { 'Idempotency-Key': linkKey(`item-${index}`) },
          body: { checklist_item_id: chosen.item_id, expected_version_id: head.head_version_id },
        }),
      );
      expect(linked.changed).toBe(true);
      expect(linked.checklist_item_id).toBe(chosen.item_id);
    }
    const coverage = await gateway.call((client) =>
      getRequirementCoverage({ client, path: { p: PROJECT, r } }),
    );
    for (const chosen of page.items) {
      expect(
        coverage.targets.some((row) => row.checklist_item_id === chosen.item_id),
        chosen.item_id,
      ).toBe(true);
    }
    // Items linked through the item show the manual cases they carry.
    expect(coverage.cases.map((row) => row.code)).toEqual(
      expect.arrayContaining(['TC-001', 'TC-002', 'SHOP-601', 'SHOP-602']),
    );
  });

  it('links every manual case across all pages and coverage returns it directly', async () => {
    const cases: ManualCaseListItemDto[] = [];
    let cursor: string | null = null;
    do {
      const page = await gateway.call((client) =>
        listManualCases({
          client,
          path: { p: PROJECT },
          query: cursor === null ? {} : { cursor },
        }),
      );
      cases.push(...page.items);
      cursor = page.next_cursor;
    } while (cursor !== null);
    expect(cases.length).toBeGreaterThan(1);
    const r = requirementId(3);
    const head = await gateway.call((client) =>
      getRequirement({ client, path: { p: PROJECT, r } }),
    );
    for (const [index, chosen] of cases.entries()) {
      const linked = await gateway.call((client) =>
        createRequirementLink({
          client,
          path: { p: PROJECT, r },
          headers: { 'Idempotency-Key': linkKey(`case-${index}`) },
          body: {
            manual_test_case_id: chosen.case_id,
            expected_version_id: head.head_version_id,
          },
        }),
      );
      expect(linked.changed).toBe(true);
      expect(linked.manual_test_case_id).toBe(chosen.case_id);
    }
    const coverage: RequirementCoverageResponse = await gateway.call((client) =>
      getRequirementCoverage({ client, path: { p: PROJECT, r } }),
    );
    for (const chosen of cases) {
      expect(
        coverage.cases.find((row) => row.case_id === chosen.case_id)?.link_path,
        chosen.code,
      ).toBe('direct');
      expect(
        coverage.targets.some((row) => row.manual_test_case_id === chosen.case_id),
        chosen.code,
      ).toBe(true);
    }
  });

  it('refuses a case id no list offers with the corpus target-invalid refusal', async () => {
    const r = requirementId(2);
    const head = await gateway.call((client) =>
      getRequirement({ client, path: { p: PROJECT, r } }),
    );
    const cause = await rejectionOf(
      gateway.call((client) =>
        createRequirementLink({
          client,
          path: { p: PROJECT, r },
          headers: { 'Idempotency-Key': linkKey('unknown') },
          body: {
            manual_test_case_id: '018f0000-0000-7000-8000-000000000999',
            expected_version_id: head.head_version_id,
          },
        }),
      ),
    );
    expect(isApiRequestError(cause)).toBe(true);
    if (isApiRequestError(cause)) {
      expect(cause.error.status).toBe(422);
      expect(cause.error.code).toBe('request_invalid');
    }
  });

  /** The seeded story: requirement 2 pins one link at version 1. */
  async function staleLink() {
    const r = requirementId(2);
    const view = await gateway.call((client) =>
      getRequirementCoverage({ client, path: { p: PROJECT, r } }),
    );
    const [stale] = view.targets.filter((row) => row.stale);
    const path = { p: PROJECT, r, l: stale!.link_id };
    const versions = {
      pinned_version_id: stale!.version_id,
      expected_version_id: view.head_version_id,
    };
    return { r, path, versions, view };
  }

  async function statusOf(call: Promise<unknown>) {
    const cause = await rejectionOf(call);
    return isApiRequestError(cause) ? [cause.error.status, cause.error.details] : cause;
  }

  it('records a dismissal for the head, once, and counts it apart from stale', async () => {
    const { r, path, versions, view } = await staleLink();
    expect([view.stale_link_count, view.reviewed_stale_link_count]).toEqual([1, 0]);
    const dismiss = (reason: string, suffix: string) =>
      gateway.call((client) =>
        dismissRequirementLink({
          client,
          path,
          headers: { 'Idempotency-Key': linkKey(suffix) },
          body: { ...versions, reason },
        }),
      );

    expect(await dismiss(' Wording only. ', 'dismiss')).toMatchObject({ changed: true });
    expect(await dismiss('Wording only.', 'dismiss-again')).toMatchObject({ changed: false });
    expect(await statusOf(dismiss('Another reason.', 'dismiss-other'))).toEqual([409, []]);
    const after = await gateway.call((client) =>
      getRequirementCoverage({ client, path: { p: PROJECT, r } }),
    );
    expect([after.stale_link_count, after.reviewed_stale_link_count]).toEqual([1, 1]);
    expect(after.targets.find((row) => row.stale)?.review?.reason).toBe('Wording only.');
    expect(VALIDATOR.validateResponse('getRequirementCoverage', 200, after).errors).toEqual([]);
  });

  it('refuses a secret-shaped or over-long reason on /reason and accepts 500 characters', async () => {
    const { path, versions } = await staleLink();
    const dismiss = (reason: string, suffix: string) =>
      gateway.call((client) =>
        dismissRequirementLink({
          client,
          path,
          headers: { 'Idempotency-Key': linkKey(suffix) },
          body: { ...versions, reason },
        }),
      );
    const planted = 'ghp_' + 'a'.repeat(36);

    expect(await statusOf(dismiss(planted, 'planted'))).toEqual([
      422,
      [{ path: '/reason', reason: 'secret_value_detected' }],
    ]);
    expect(await statusOf(dismiss('a'.repeat(501), 'long'))).toEqual([
      422,
      [{ path: '/reason', reason: 'too_long' }],
    ]);
    expect(await dismiss('a'.repeat(500), 'limit')).toMatchObject({ changed: true });
  });

  it('relinks under the same link id and refuses the replay with 412', async () => {
    const { r, path, versions } = await staleLink();
    const relink = (suffix: string) =>
      gateway.call((client) =>
        relinkRequirementLink({
          client,
          path,
          headers: { 'Idempotency-Key': linkKey(suffix) },
          body: versions,
        }),
      );

    const moved = await relink('relink');
    expect(moved).toMatchObject({ link_id: path.l, version_id: versions.expected_version_id });
    expect(VALIDATOR.validateResponse('relinkRequirementLink', 200, moved).errors).toEqual([]);
    const replay = await rejectionOf(relink('relink-again'));
    expect(isApiRequestError(replay) && replay.error.status).toBe(412);
    const after = await gateway.call((client) =>
      getRequirementCoverage({ client, path: { p: PROJECT, r } }),
    );
    expect(after.stale_link_count).toBe(0);
  });
});
