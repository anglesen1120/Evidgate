import { HttpHeaders, HttpRequest } from '@angular/common/http';

import { AuthoringCasesFixtureScenario } from './fixture-authoring-cases';
import type { FixtureEntry } from './fixture-catalog';
import { isRecord, VALIDATOR } from './fixture-contract.support';
import { GeneratedCaseRegistry } from './fixture-generated-cases';
import { GenerationFixtureScenario } from './fixture-generation-scenario';
import { ManualRunsFixtureScenario } from './fixture-manual-run-scenario';
import { MANUAL_RUN_PROJECT as PROJECT } from './fixture-manual-run-seed';
import { RequirementCoverageFixtureScenario } from './fixture-requirement-coverage';
import { requirementId } from './fixture-requirement-seed';
import { RequirementsFixtureScenario } from './fixture-requirements';
import { ReportsFixtureScenario } from './fixture-reports';
import { parseReportDocument } from '../../shared/ui/report-document/report-document';

const BASE = `/projects/${PROJECT}/authoring`;
const NODE = '018f0000-0000-7000-8000-000000000101';
const ok = (): string => 'ok';

interface Scenario {
  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined;
}

let keys = 0;

function get(scenario: Scenario, path: string, query = ''): FixtureEntry | undefined {
  return scenario.entry(new HttpRequest('GET', path + query), path, ok);
}

function post(
  scenario: Scenario,
  path: string,
  body: unknown,
  headers: Record<string, string> = {},
): FixtureEntry | undefined {
  keys += 1;
  const options = {
    headers: new HttpHeaders({ 'Idempotency-Key': `key-${keys}`, ...headers }),
  };
  return scenario.entry(new HttpRequest('POST', path, body, options), path, ok);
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

/** One session whose requirement was generated into accepted test cases. */
function acceptedSession() {
  const registry = new GeneratedCaseRegistry();
  const requirements = new RequirementsFixtureScenario();
  const coverage = new RequirementCoverageFixtureScenario((project, id) =>
    requirements.head(project, id),
  );
  const generation = new GenerationFixtureScenario(
    (project, id) => requirements.head(project, id),
    (...linked) => coverage.linkGenerated(...linked),
    registry,
    () => 'Đăng nhập',
  );
  const manualRuns = new ManualRunsFixtureScenario(registry);
  const reports = new ReportsFixtureScenario((project, run) =>
    manualRuns.reportSource(project, run),
  );
  const accept = (body: unknown) => {
    const receipt = valid(post(generation, `${BASE}/generations`, body));
    const path = `${BASE}/generations/${String(receipt['generation_id'])}`;
    const refs = rowsOf(valid(get(generation, path))['output_refs']).map((ref) => ({
      entity_kind: ref['entity_kind'],
      entity_id: ref['entity_id'],
      version_no: ref['version_no'],
    }));
    valid(post(generation, `${path}/accept`, { refs }, { 'If-Match': '"4"' }));
    return refs;
  };
  const items = accept({
    action: 'checklist',
    requirement_ids: [requirementId(1)],
    feature_node_id: NODE,
  });
  const cases = accept({
    action: 'test_case',
    checklist_item_ids: items.map((ref) => ref.entity_id),
  });
  const caseIds = cases.map((ref) => String(ref.entity_id));
  return { registry, manualRuns, reports, caseIds };
}

function startRun(manualRuns: ManualRunsFixtureScenario, selection: Record<string, unknown>) {
  const path = `/projects/${PROJECT}/manual-runs`;
  return valid(post(manualRuns, path, { name: 'Run', build_label: 'b1', selection }));
}

describe('accepted generated cases', () => {
  it('are offered to the case picker ahead of the sample cases', () => {
    const { registry, caseIds } = acceptedSession();
    const picker = new AuthoringCasesFixtureScenario(registry);
    const path = `${BASE}/manual-cases`;

    const page = valid(picker.entry(new HttpRequest('GET', `${path}?limit=2`), 'empty'));

    expect(rowsOf(page['items']).map((row) => row['case_id'])).toEqual(caseIds);
  });

  it('make a run of their steps, whose summary and report name the covered requirement', () => {
    const { manualRuns, reports, caseIds } = acceptedSession();
    const run = startRun(manualRuns, { requirement_ids: [requirementId(1)] });
    const runId = String(run['run_id']);
    const detail = valid(get(manualRuns, `/manual-runs/${runId}`));
    const rows = rowsOf(detail['cases']);
    expect(rows.map((row) => row['manual_test_case_id'])).toEqual(caseIds);
    expect(JSON.stringify(rows[0]?.['content'])).toContain('"action"');
    const body = {
      scope_kind: 'manual_run',
      selected_ids: [runId],
      sections: ['test_plan', 'test_cases', 'traceability', 'execution'],
      language: 'vi',
    };
    const early = post(reports, `${BASE}/reports`, body);
    expect(JSON.stringify(early?.document.body)).toContain('run_not_closed');

    valid(
      post(manualRuns, `/manual-runs/${runId}/results`, {
        run_case_id: rows[0]?.['run_case_id'],
        status: 'failed',
      }),
    );
    valid(post(manualRuns, `/manual-runs/${runId}/close`, {}));
    const summary = valid(get(manualRuns, `/manual-runs/${runId}/summary`));
    expect(rowsOf(summary['requirements']).map((row) => row['requirement_id'])).toEqual([
      requirementId(1),
    ]);
    expect(rowsOf(summary['features']).map((row) => row['title'])).toEqual(['Đăng nhập']);

    const job = valid(post(reports, `${BASE}/reports`, body));
    const jobPath = `${BASE}/reports/jobs/${String(job['job_id'])}`;
    get(reports, jobPath);
    get(reports, jobPath);
    const done = valid(get(reports, jobPath));
    const report = valid(get(reports, `${BASE}/reports/${String(done['report_id'])}`));
    expect(report['scope_kind']).toBe('manual_run');
    expect(parseReportDocument(report['payload'])).not.toBeNull();
    const payload = JSON.stringify(report['payload']);
    expect(payload).toContain('"selected":[{"id":"' + runId + '","title":"Run"}]');
    expect(payload).toContain('"covered_requirements":1');
    expect(payload).toContain('"total_cases":2');
    expect(payload).not.toContain('SHOP-101');
  });

  it('refuse a report of a run this project does not hold', () => {
    const { reports } = acceptedSession();

    const refused = post(reports, `${BASE}/reports`, {
      scope_kind: 'manual_run',
      selected_ids: [NODE],
      sections: ['execution'],
      language: 'en',
    });

    expect(refused?.document.status).toBe(422);
    expect(JSON.stringify(refused?.document.body)).toContain('unknown_selection');
  });
});
