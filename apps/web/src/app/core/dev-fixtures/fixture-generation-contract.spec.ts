import { HttpHeaders, HttpRequest } from '@angular/common/http';

import type { FixtureEntry } from './fixture-catalog';
import { isRecord, VALIDATOR } from './fixture-contract.support';
import { GenerationFixtureScenario } from './fixture-generation-scenario';
import { RequirementCoverageFixtureScenario } from './fixture-requirement-coverage';
import { requirementId } from './fixture-requirement-seed';
import { RequirementsFixtureScenario } from './fixture-requirements';

const PROJECT = '018f0000-0000-7000-8000-000000000001';
const NODE = '018f0000-0000-7000-8000-000000000101';
const BASE = `/projects/${PROJECT}/authoring`;
const ok = (): string => 'ok';

function session() {
  const requirements = new RequirementsFixtureScenario();
  const coverage = new RequirementCoverageFixtureScenario((project, id) =>
    requirements.head(project, id),
  );
  const generation = new GenerationFixtureScenario(
    (project, id) => requirements.head(project, id),
    (...linked) => coverage.linkGenerated(...linked),
  );
  const get = (path: string, query = '') =>
    generation.entry(new HttpRequest('GET', path + query), path, ok);
  const post = (path: string, body: unknown, headers: Record<string, string> = {}) =>
    generation.entry(
      new HttpRequest('POST', path, body, { headers: new HttpHeaders(headers) }),
      path,
      ok,
    );
  return { coverage, get, post };
}

function valid(entry: FixtureEntry | undefined): Record<string, unknown> {
  const document = entry?.document;
  const body = document?.body;
  expect(
    VALIDATOR.validateResponse(document?.operation_id ?? '', document?.status ?? 0, body).errors,
  ).toEqual([]);
  return isRecord(body) ? body : {};
}

function rowsOf(value: unknown): Record<string, unknown>[] {
  return Array.isArray(value) ? value.filter(isRecord) : [];
}

describe('generation fixtures', () => {
  const request = {
    action: 'checklist',
    requirement_ids: [requirementId(1)],
    feature_node_id: NODE,
  };

  it('walks requirement, drafts, accept, coverage link and test cases', () => {
    const { coverage, get, post } = session();
    expect(valid(post(`${BASE}/generations/estimate`, request))['output_kind']).toBe('checklist');
    const receipt = valid(post(`${BASE}/generations`, request));
    const run = `${BASE}/generations/${String(receipt['generation_id'])}`;
    const detail = valid(get(run));
    expect(rowsOf(detail['requirements'])[0]?.['requirement_id']).toBe(requirementId(1));
    const drafts = rowsOf(
      valid(
        get(
          `${BASE}/checklist-items`,
          `?state=draft&generation_id=${String(detail['generation_id'])}`,
        ),
      )['items'],
    );
    expect(drafts).toHaveLength(2);

    const refs = rowsOf(detail['output_refs']).map((ref) => ({
      entity_kind: ref['entity_kind'],
      entity_id: ref['entity_id'],
      version_no: ref['version_no'],
    }));
    valid(post(`${run}/accept`, { refs }, { 'If-Match': '"4"' }));
    expect(rowsOf(valid(get(run))['accepted_refs'])).toHaveLength(2);

    const itemIds = drafts.map((item) => String(item['item_id']));
    const active = rowsOf(valid(get(`${BASE}/checklist-items`, '?state=active'))['items']);
    expect(active.map((item) => item['item_id'])).toEqual(expect.arrayContaining(itemIds));
    const path = `${BASE}/requirements/${requirementId(1)}/coverage`;
    const linked = coverage.entry(new HttpRequest('GET', path), path, ok);
    expect(JSON.stringify(valid(linked))).toContain(itemIds[0]);

    const cases = { action: 'test_case', checklist_item_ids: itemIds };
    const made = valid(post(`${BASE}/generations`, cases));
    const testRun = valid(get(`${BASE}/generations/${String(made['generation_id'])}`));
    const first = rowsOf(testRun['output_refs'])[0];
    expect(first?.['entity_kind']).toBe('manual_test_case');
    valid(get(`${BASE}/manual-cases/${String(first?.['entity_id'])}`));
  });

  it('leaves a request naming an unknown requirement to the static corpus', () => {
    const { post } = session();
    const unknown = { ...request, requirement_ids: [requirementId(9999)] };

    expect(post(`${BASE}/generations`, unknown)).toBeUndefined();
  });

  it('refuses an accept quoting a stale version', () => {
    const { get, post } = session();
    const receipt = valid(post(`${BASE}/generations`, request));
    const run = `${BASE}/generations/${String(receipt['generation_id'])}`;
    const refs = rowsOf(valid(get(run))['output_refs']);

    expect(post(`${run}/accept`, { refs }, { 'If-Match': '"1"' })?.document.status).toBe(412);
  });
});
