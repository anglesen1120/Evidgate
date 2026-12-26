import { HttpRequest } from '@angular/common/http';
import { VALIDATOR, isRecord } from './fixture-contract.support';
import { manualRunReleaseList } from './fixture-manual-run-releases';
import { ManualRunsFixtureScenario } from './fixture-manual-run-scenario';
import { MANUAL_RUN_PROJECT } from './fixture-manual-run-seed';
import { createManualRunState } from './fixture-manual-run-state';

describe('manual run fixture detail', () => {
  it('serves every seeded run with the stored content shape the contract states', () => {
    const scenario = new ManualRunsFixtureScenario();
    for (const run of createManualRunState().runs) {
      const path = `/manual-runs/${run.runId}`;
      const entry = scenario.entry(new HttpRequest('GET', path), path, () => 'ok');
      const body = entry?.document.body;
      expect(VALIDATOR.validateResponse('getManualRun', 200, body).errors, run.name).toEqual([]);
      const first: unknown =
        isRecord(body) && Array.isArray(body['cases']) ? body['cases'][0] : null;
      const content = isRecord(first) ? first['content'] : null;
      const document = isRecord(content) ? content['steps'] : null;
      expect(isRecord(document) && Array.isArray(document['steps']), run.name).toBe(true);
    }
  });
});

describe('manual run fixture releases', () => {
  const path = `/projects/${MANUAL_RUN_PROJECT}/releases`;
  const reviewSession = (operation: string) =>
    operation === 'listPermissions' ? 'manual-run-write' : 'ok';

  it('offers releases the run accepts, with one draft it refuses', () => {
    const entry = manualRunReleaseList(new HttpRequest('GET', path), path, reviewSession);
    const body = entry?.document.body;
    expect(VALIDATOR.validateResponse('listReleases', 200, body).errors).toEqual([]);
    const items = isRecord(body) && Array.isArray(body['items']) ? body['items'] : [];
    const scenario = new ManualRunsFixtureScenario();
    const create = `/projects/${MANUAL_RUN_PROJECT}/manual-runs`;
    const statuses = items.filter(isRecord).map((item, index) => {
      const request = new HttpRequest('POST', create, {
        name: 'Fixture run',
        build_label: 'fixture build',
        release_id: item['release_id'],
        selection: { feature_node_id: MANUAL_RUN_PROJECT },
      }).clone({ setHeaders: { 'Idempotency-Key': `release-${index}` } });
      const answer = scenario.entry(request, create, () => 'ok');
      return [item['state'], answer?.document.status];
    });
    expect(statuses).toEqual([
      ['active', 201],
      ['active', 201],
      ['draft', 422],
    ]);
  });

  it('leaves every other session and project to the release corpus', () => {
    const request = new HttpRequest('GET', path);
    expect(manualRunReleaseList(request, path, () => 'ok')).toBeUndefined();
    const other = '/projects/018f0000-0000-7000-8000-00000000f805/releases';
    expect(
      manualRunReleaseList(new HttpRequest('GET', other), other, reviewSession),
    ).toBeUndefined();
  });
});
