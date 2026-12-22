import { HttpRequest } from '@angular/common/http';
import {
  createRequirementLink,
  getRequirement,
  getRequirementCoverage,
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
});
