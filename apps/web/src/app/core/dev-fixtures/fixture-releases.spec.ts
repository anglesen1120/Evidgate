import { HttpRequest } from '@angular/common/http';
import type { ErrorEnvelope, ReleaseDecision, ReleaseDetail, ReleasePage } from '@evidgate/sdk';

import type { FixtureEntry } from './fixture-catalog';
import { ReleasesFixtureScenario } from './fixture-releases';

const BASE = 'http://localhost:3000/v1';
const scenario = new ReleasesFixtureScenario();

type ErrorBody = ErrorEnvelope['error'];

function errorOf(entry: FixtureEntry | undefined): ErrorBody {
  if (entry === undefined) throw new Error('no fixture entry');
  const body: unknown = entry.document.body;
  if (typeof body !== 'object' || body === null || !('error' in body)) {
    throw new Error('the fixture body is not an error envelope');
  }
  return body.error as ErrorBody;
}

function get(path: string, variant: Record<string, string> = {}, requestId = 'req-s805') {
  const request = new HttpRequest('GET', `${BASE}${path}`);
  const relative = path.split('?')[0] ?? path;
  const entry = scenario.entry(request, relative, (operation) => variant[operation] ?? 'ok');
  return { entry, requestId };
}

function bodyOf<T>(path: string, variant: Record<string, string> = {}): T {
  const entry = get(path, variant).entry;
  if (entry === undefined) throw new Error(`no fixture for ${path}`);
  expect(entry.document.status).toBe(200);
  return entry.document.body as T;
}

const OWN_IDS = [
  's805-pass',
  's805-fail',
  's805-inconclusive',
  's805-manual',
  's805-pending',
  's805-none',
  's805-partial',
  's805-stale',
  's805-missing-pass',
  's805-missing-fail',
  's805-missing-inconclusive',
  's805-label',
  's805-mixed',
  's805-multirun',
  's805-100-pass',
  's805-100-fail',
  's805-100-inconclusive',
  's805-long',
  's805-draft',
  's805-newer',
  's805-not-evaluated',
  's805-canceled',
  's805-predates',
  's805-late-open',
  's805-states',
];

describe('ReleasesFixtureScenario', () => {
  it('lists pending, PASS, FAIL, INCONCLUSIVE, a long name and draft/active rows', () => {
    const page = bodyOf<ReleasePage>('/projects/p-1/releases');
    const decisions = page.items.map((row) => row.decision ?? row.decision_status);
    expect(decisions).toEqual(expect.arrayContaining(['PASS', 'FAIL', 'INCONCLUSIVE', 'pending']));
    expect(page.items.some((row) => row.name.length > 80)).toBe(true);
    expect(page.items.some((row) => row.state === 'draft')).toBe(true);
    expect(page.items.some((row) => row.state === 'active')).toBe(true);
    expect(page.next_cursor).toBeNull();
  });

  it('serves the empty, withheld and two-page list variants', () => {
    expect(bodyOf<ReleasePage>('/projects/p-1/releases', { listReleases: 'empty' })).toEqual({
      items: [],
      next_cursor: null,
    });
    const withheld = bodyOf<ReleasePage>('/projects/p-1/releases', { listReleases: 'withheld' });
    expect(withheld.items.length).toBeGreaterThan(0);
    expect(
      withheld.items.every((row) => row.decision_status === null && row.decision === null),
    ).toBe(true);

    const first = bodyOf<ReleasePage>('/projects/p-1/releases', { listReleases: 'two-pages' });
    expect(first.next_cursor).toBe('s805-list-page-2');
    const second = bodyOf<ReleasePage>('/projects/p-1/releases?cursor=s805-list-page-2', {
      listReleases: 'two-pages',
    });
    expect(second.next_cursor).toBeNull();
    expect(second.items.map((row) => row.release_id)).toEqual(['s805-pending', 's805-draft']);
    expect(get('/projects/p-1/releases', { listReleases: 'nope' }).entry).toBeUndefined();
  });

  it.each([
    ['unauthorized', 401, 'unauthenticated'],
    ['forbidden', 403, 'forbidden'],
    ['rate-limited', 429, 'rate_limited'],
    ['unavailable', 503, 'unavailable'],
  ] as const)('list refusal variant %s answers %i', (variant, status, code) => {
    const { entry } = get('/projects/p-1/releases', { listReleases: variant });
    expect(entry?.document.status).toBe(status);
    const error = errorOf(entry);
    expect(error.code).toBe(code);
    if (variant === 'forbidden') expect(error.message).toContain('run:read');
    if (status === 429) expect(entry?.document.headers['Retry-After']).toBe('30');
    if (status === 503) expect(entry?.document.headers['Retry-After']).toBe('15');
  });

  it('answers every own release id with its detail, including empty, label-only and 100 components', () => {
    for (const id of OWN_IDS) {
      const detail = bodyOf<ReleaseDetail>(`/releases/${id}`);
      expect(detail.release_id).toBe(id);
    }
    expect(bodyOf<ReleaseDetail>('/releases/s805-none').components).toEqual([]);
    const label = bodyOf<ReleaseDetail>('/releases/s805-label');
    expect(label.components.find((c) => c.component_key === 'mobile')?.digest).toBeUndefined();
    const multi = bodyOf<ReleaseDetail>('/releases/s805-multirun');
    expect(multi.bound_runs.filter((r) => r.component_key === 'web').length).toBeGreaterThan(1);
    for (const id of ['s805-100-pass', 's805-100-fail', 's805-100-inconclusive']) {
      expect(bodyOf<ReleaseDetail>(`/releases/${id}`).components).toHaveLength(100);
      const decision = bodyOf<ReleaseDecision>(`/releases/${id}/decision`);
      expect(decision.components).toHaveLength(100);
      expect(decision.components?.filter((c) => c.status === 'missing')).toHaveLength(1);
    }
  });

  it('keeps a missing component in the stored aggregate for PASS, FAIL and INCONCLUSIVE', () => {
    for (const [id, stored] of [
      ['s805-missing-pass', 'PASS'],
      ['s805-missing-fail', 'FAIL'],
      ['s805-missing-inconclusive', 'INCONCLUSIVE'],
    ] as const) {
      const decision = bodyOf<ReleaseDecision>(`/releases/${id}/decision`);
      expect(decision.status).toBe('aggregated');
      expect(decision.decision).toBe(stored);
      const missingRows = decision.components?.filter((c) => c.status === 'missing') ?? [];
      expect(missingRows.length).toBeGreaterThan(0);
      expect(
        missingRows.every((c) => c.run_id === null && c.reasons.includes('component_run_unbound')),
      ).toBe(true);
    }
  });

  it('serves pending, stale digest, mixed policy and label-only states from their ids', () => {
    const pending = bodyOf<ReleaseDecision>('/releases/s805-pending/decision');
    expect(pending.status).toBe('pending');
    expect(pending.decision).toBeNull();
    expect(bodyOf<ReleaseDecision>('/releases/s805-stale/decision').reasons).toContain(
      'component_digest_mismatch',
    );
    expect(bodyOf<ReleaseDecision>('/releases/s805-mixed/decision').reasons).toContain(
      'mixed_policy_revisions',
    );
    const partial = bodyOf<ReleaseDecision>('/releases/s805-partial/decision');
    expect(partial.reasons).toContain('component_run_unbound');
    expect(partial.components?.filter((c) => c.status === 'missing').map((c) => c.reasons)).toEqual(
      [['component_run_unbound'], ['component_run_unbound']],
    );
  });

  it.each([
    ['getRelease', '/releases/s805-pass'],
    ['getReleaseDecision', '/releases/s805-pass/decision'],
  ] as const)(
    '%s serves its refusal variants with retry-after and request id',
    (operation, path) => {
      const forbidden = get(path, { [operation]: 'forbidden' }).entry;
      expect(forbidden?.document.status).toBe(403);
      expect(errorOf(forbidden).message).toContain(
        operation === 'getRelease' ? 'run:read' : 'decision:read',
      );
      expect(get(path, { [operation]: 'unauthorized' }).entry?.document.status).toBe(401);
      expect(get(path, { [operation]: 'not-found' }).entry?.document.status).toBe(404);
      const limited = get(path, { [operation]: 'rate-limited' }).entry;
      expect(limited?.document.status).toBe(429);
      expect(limited?.document.headers['Retry-After']).toBe('30');
      const unavailable = get(path, { [operation]: 'unavailable' }).entry;
      expect(unavailable?.document.status).toBe(503);
      expect(unavailable?.document.headers['Retry-After']).toBe('15');
      expect(errorOf(unavailable).request_id).toBe(unavailable?.document.headers['X-Request-Id']);
    },
  );

  it('names a bound run as every evaluated component run, the last one when several are bound', () => {
    for (const id of ['s805-pass', 's805-multirun', 's805-100-pass', 's805-100-fail']) {
      const detail = bodyOf<ReleaseDetail>(`/releases/${id}`);
      const decision = bodyOf<ReleaseDecision>(`/releases/${id}/decision`);
      for (const component of decision.components ?? []) {
        if (component.status !== 'evaluated') continue;
        const bound = detail.bound_runs
          .filter((row) => row.component_key === component.component_id)
          .map((row) => row.run_id);
        expect(bound).toContain(component.run_id);
      }
    }
    const multi = bodyOf<ReleaseDecision>('/releases/s805-multirun/decision');
    expect(multi.components?.find((c) => c.component_id === 'web')?.run_id).toBe('run-web-11c');
    const large = bodyOf<ReleaseDecision>('/releases/s805-100-pass/decision');
    expect(large.components?.[0]?.run_id).toBe('run-s805-1');
  });

  it('answers a pending decision for the catalog release the run detail links to', () => {
    const pending = bodyOf<ReleaseDecision>(
      '/releases/018f0000-0000-7000-8000-000000000091/decision',
    );
    expect(pending.status).toBe('pending');
    expect(pending.release_id).toBe('018f0000-0000-7000-8000-000000000091');
    // The detail of that id stays with the catalog rows.
    expect(get('/releases/018f0000-0000-7000-8000-000000000091').entry).toBeUndefined();
  });

  it('returns undefined for ids it does not own', () => {
    expect(get('/releases/other-release').entry).toBeUndefined();
    expect(get('/releases/other-release/decision').entry).toBeUndefined();
  });
});
