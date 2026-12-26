import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ReleaseDecision, ReleaseDetail } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { ReleaseViewStore } from './release-view.store';

function detail(id: string): ReleaseDetail {
  return {
    release_id: id,
    project_id: 'p-1',
    name: `Release ${id}`,
    state: 'active',
    created_by: 'user:1',
    created_at: '2026-12-01T00:00:00Z',
    version: 1,
    components: [{ component_key: 'web', digest: `sha256:${'a'.repeat(64)}` }],
    bound_runs: [{ run_id: 'run-1', component_key: 'web', bound_at: '2026-12-01T00:00:01Z' }],
  };
}

function decision(id: string, patch: Partial<ReleaseDecision> = {}): ReleaseDecision {
  return {
    status: 'aggregated',
    decision: 'PASS',
    release_id: id,
    id: 'dec-1',
    policy_revision_id: 'pr-1',
    completeness: 'complete',
    reasons: [],
    components: [
      {
        component_id: 'web',
        run_id: 'run-1',
        evidence_revision: 2,
        status: 'evaluated',
        decision: 'PASS',
        reasons: [],
        completeness: 'complete',
        outcome: 'all_passed',
        policy_hash: 'sha256:policy-hash',
        evidence_state: 'current',
        evidence_at: '2026-12-01T00:00:30Z',
        late_until: null,
      },
    ],
    manual_inputs: [],
    inputs_hash: 'h',
    created_at: '2026-12-01T00:01:00Z',
    ...patch,
  };
}

function refusal(kind: ApiError['kind'], status: number, patch: Partial<ApiError> = {}) {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Refused.',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...patch,
  });
}

// `Promise.withResolvers` is ES2024 and this project's lib is ES2022.
function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

describe('ReleaseViewStore', () => {
  const get = vi.fn<(id: string) => Promise<ReleaseDetail>>();
  const decisionRead = vi.fn<(id: string) => Promise<ReleaseDecision>>();

  function store(): InstanceType<typeof ReleaseViewStore> {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ReleaseViewStore,
        { provide: ReleasesDataService, useValue: { get, decision: decisionRead } },
      ],
    });
    return TestBed.inject(ReleaseViewStore);
  }

  beforeEach(() => {
    get.mockReset();
    decisionRead.mockReset();
  });
  afterEach(() => TestBed.resetTestingModule());

  it('reads the release and the decision as independent regions', async () => {
    get.mockResolvedValue(detail('r1'));
    decisionRead.mockResolvedValue(decision('r1'));
    const s = store();
    await s.load('r1');
    expect(get).toHaveBeenCalledExactlyOnceWith('r1');
    expect(decisionRead).toHaveBeenCalledExactlyOnceWith('r1');
    expect(s.releaseStatus()).toBe('ready');
    expect(s.decisionStatus()).toBe('ready');
    expect(s.view()?.decision?.aggregate).toMatchObject({ kind: 'stored', passing: true });
    expect(s.view()?.components[0]?.evaluation?.decision).toBe('PASS');
  });

  it('shows the components and a stated refusal when the decision read is 403', async () => {
    get.mockResolvedValue(detail('r1'));
    decisionRead.mockRejectedValue(
      refusal('forbidden', 403, { code: 'permission_denied', requestId: 'req-dec' }),
    );
    const s = store();
    await s.load('r1');
    expect(s.releaseStatus()).toBe('ready');
    expect(s.view()?.components.map((c) => c.componentKey)).toEqual(['web']);
    expect(s.view()?.components[0]?.evaluation).toBeNull();
    expect(s.view()?.decision).toBeNull();
    expect(s.decisionStatus()).toBe('forbidden');
    expect(s.decisionError()).toMatchObject({ kind: 'forbidden', requestId: 'req-dec' });
  });

  it('maps a 403 or 404 on the release read to its own region state', async () => {
    for (const [kind, status, expected] of [
      ['forbidden', 403, 'forbidden'],
      ['not_found', 404, 'not-found'],
    ] as const) {
      TestBed.resetTestingModule();
      get.mockRejectedValue(refusal(kind, status));
      decisionRead.mockResolvedValue(decision('r1'));
      const s = store();
      await s.load('r1');
      expect(s.releaseStatus()).toBe(expected);
      expect(s.releaseError()?.status).toBe(status);
      expect(s.decisionStatus()).toBe('ready');
      expect(s.view()).toBeNull();
    }
  });

  it('keeps 429 and 503 retry-after and request id from both reads', async () => {
    for (const status of [429, 503] as const) {
      TestBed.resetTestingModule();
      const kind = status === 429 ? 'rate_limited' : 'unavailable';
      get.mockRejectedValue(refusal(kind, status, { retryAfterSeconds: 15, requestId: 'req-g' }));
      decisionRead.mockRejectedValue(
        refusal(kind, status, { retryAfterSeconds: 15, requestId: 'req-d' }),
      );
      const s = store();
      await s.load('r1');
      expect(s.releaseError()).toMatchObject({ status, retryAfterSeconds: 15, requestId: 'req-g' });
      expect(s.decisionError()).toMatchObject({
        status,
        retryAfterSeconds: 15,
        requestId: 'req-d',
      });
    }
  });

  it('drops a stale answer for a previous release id', async () => {
    const oldRelease = deferred<ReleaseDetail>();
    const oldDecision = deferred<ReleaseDecision>();
    get.mockReturnValueOnce(oldRelease.promise).mockResolvedValueOnce(detail('r2'));
    decisionRead.mockReturnValueOnce(oldDecision.promise).mockResolvedValueOnce(decision('r2'));
    const s = store();
    const firstLoad = s.load('r1');
    await s.load('r2');
    oldRelease.resolve(detail('r1'));
    oldDecision.resolve(decision('r1', { decision: 'FAIL' }));
    await firstLoad;
    expect(s.view()?.header.releaseId).toBe('r2');
    expect(s.view()?.decision?.aggregate).toMatchObject({ decision: 'PASS' });
    expect(s.releaseStatus()).toBe('ready');
  });

  it('retries one region without re-reading the other', async () => {
    get.mockResolvedValueOnce(detail('r1'));
    decisionRead
      .mockRejectedValueOnce(refusal('unavailable', 503, { requestId: 'req-1' }))
      .mockResolvedValueOnce(decision('r1'));
    const s = store();
    await s.load('r1');
    expect(s.decisionStatus()).toBe('error');
    await s.retryDecision();
    expect(get).toHaveBeenCalledTimes(1);
    expect(s.decisionStatus()).toBe('ready');
    expect(s.decisionError()).toBeNull();
    expect(s.view()?.decision?.aggregate).toMatchObject({ passing: true });
  });
});
