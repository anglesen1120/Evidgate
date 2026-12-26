import type { ReleaseDecision, ReleaseDetail, ReleaseSummary } from '@evidgate/sdk';

import { aggregateOfSummary, releaseViewOf, rowOfSummary, type Verdict } from './release-model';

type ComponentDecision = NonNullable<ReleaseDecision['components']>[number];

function detail(patch: Partial<ReleaseDetail> = {}): ReleaseDetail {
  return {
    release_id: 'rel-1',
    project_id: 'p-1',
    name: 'Web 2026.12',
    state: 'active',
    created_by: 'user:018f0000-0000-7000-8000-000000000001',
    created_at: '2026-12-01T00:00:00Z',
    version: 2,
    components: [
      { component_key: 'web', label: 'web-1.2.3', digest: `sha256:${'a'.repeat(64)}` },
      { component_key: 'worker', digest: `sha256:${'b'.repeat(64)}` },
    ],
    bound_runs: [
      { run_id: 'run-1', component_key: 'web', bound_at: '2026-12-01T00:00:01Z' },
      { run_id: 'run-2', component_key: 'web', bound_at: '2026-12-01T00:00:02Z' },
    ],
    ...patch,
  };
}

function evaluated(key: string, decision: Verdict): ComponentDecision {
  return {
    component_id: key,
    run_id: `run-${key}`,
    evidence_revision: 3,
    status: 'evaluated',
    decision,
    reasons: [],
    completeness: 'complete',
    outcome: 'all_passed',
    policy_hash: 'sha256:policy-hash',
    evidence_state: 'current',
    evidence_at: '2026-12-01T00:00:30Z',
    late_until: null,
  };
}

function missing(key: string): ComponentDecision {
  return {
    component_id: key,
    run_id: null,
    evidence_revision: null,
    status: 'missing',
    decision: null,
    reasons: ['component_not_evaluated'],
    completeness: null,
    outcome: null,
    policy_hash: null,
    evidence_state: 'no_run',
    evidence_at: null,
    late_until: null,
  };
}

function decision(patch: Partial<ReleaseDecision> = {}): ReleaseDecision {
  return {
    status: 'aggregated',
    decision: 'PASS',
    release_id: 'rel-1',
    id: 'dec-1',
    policy_revision_id: 'pr-1',
    completeness: 'complete',
    reasons: [],
    components: [evaluated('web', 'PASS'), evaluated('worker', 'PASS')],
    manual_inputs: [],
    inputs_hash: 'sha256:inputs',
    created_at: '2026-12-01T00:01:00Z',
    ...patch,
  };
}

function summary(patch: Partial<ReleaseSummary> = {}): ReleaseSummary {
  return {
    release_id: 'rel-1',
    name: 'Web 2026.12',
    state: 'active',
    created_at: '2026-12-01T00:00:00Z',
    component_count: 2,
    decision_status: 'aggregated',
    decision: 'PASS',
    completeness: 'complete',
    ...patch,
  };
}

describe('release model', () => {
  it('reads a complete, backed PASS as passing and not contradicted', () => {
    const view = releaseViewOf(detail(), decision());
    expect(view.decision?.aggregate).toEqual({
      kind: 'stored',
      decision: 'PASS',
      completeness: 'complete',
      passing: true,
      contradicted: false,
    });
    expect(view.boundComponents).toBe(1);
  });

  it('never passes a stored PASS when a component is missing', () => {
    const view = releaseViewOf(
      detail(),
      decision({ components: [evaluated('web', 'PASS'), missing('worker')] }),
    );
    expect(view.decision?.aggregate).toEqual({
      kind: 'stored',
      decision: 'PASS',
      completeness: 'complete',
      passing: false,
      contradicted: true,
    });
    expect(view.components[1]?.evaluation?.status).toBe('missing');
  });

  it('keeps a missing component non-passing under stored FAIL and INCONCLUSIVE', () => {
    for (const stored of ['FAIL', 'INCONCLUSIVE'] as const) {
      const view = releaseViewOf(
        detail(),
        decision({ decision: stored, components: [missing('web'), evaluated('worker', stored)] }),
      );
      expect(view.decision?.aggregate).toEqual({
        kind: 'stored',
        decision: stored,
        completeness: 'complete',
        passing: false,
        contradicted: false,
      });
      expect(view.components[0]?.evaluation?.status).toBe('missing');
      expect(view.components[0]?.evaluation?.decision).toBeNull();
    }
  });

  it('treats a release component the decision does not cover as missing and contradicts PASS', () => {
    const view = releaseViewOf(
      detail(),
      decision({
        decision: 'PASS',
        components: [evaluated('web', 'PASS'), evaluated('extra', 'PASS')],
      }),
    );
    expect(view.components[1]?.evaluation?.status).toBe('missing');
    expect(view.components[1]?.evaluation?.runId).toBeNull();
    expect(view.decision?.aggregate).toMatchObject({
      kind: 'stored',
      passing: false,
      contradicted: true,
    });
  });

  it('does not pass an incomplete stored PASS', () => {
    const view = releaseViewOf(detail(), decision({ completeness: 'incomplete' }));
    expect(view.decision?.aggregate).toEqual({
      kind: 'stored',
      decision: 'PASS',
      completeness: 'incomplete',
      passing: false,
      contradicted: true,
    });
  });

  it('keeps a pending decision pending with no evaluations and no evaluated time', () => {
    const pending: ReleaseDecision = {
      status: 'pending',
      decision: null,
      release_id: 'rel-1',
      id: null,
      policy_revision_id: null,
      completeness: null,
      reasons: null,
      components: null,
      manual_inputs: null,
      inputs_hash: null,
      created_at: null,
    };
    const view = releaseViewOf(detail(), pending);
    expect(view.decision?.aggregate).toEqual({ kind: 'pending' });
    expect(view.decision?.evaluatedAt).toBeNull();
    expect(view.components.map((c) => c.evaluation)).toEqual([null, null]);
  });

  it('has no decision view when the decision region was not read', () => {
    const view = releaseViewOf(detail(), null);
    expect(view.decision).toBeNull();
    expect(view.components.every((c) => c.evaluation === null)).toBe(true);
  });

  it('marks a label-only component as such, has no digest and keeps bound runs in order', () => {
    const view = releaseViewOf(
      detail({
        components: [
          { component_key: 'web', label: 'nightly' },
          { component_key: 'worker', digest: `sha256:${'b'.repeat(64)}` },
        ],
        bound_runs: [
          { run_id: 'run-1', component_key: 'worker', bound_at: 't1' },
          { run_id: 'run-2', component_key: 'worker', bound_at: 't2' },
        ],
      }),
      decision({ components: [evaluated('web', 'PASS'), missing('worker')] }),
    );
    expect(view.components[0]).toMatchObject({ labelOnly: true, digest: null, label: 'nightly' });
    expect(view.components[1]).toMatchObject({ labelOnly: false, label: null });
    expect(view.components[1]?.boundRuns.map((r) => r.runId)).toEqual(['run-1', 'run-2']);
    expect(view.boundComponents).toBe(1);
    expect(view.decision?.aggregate).toMatchObject({ passing: false, contradicted: true });
  });

  it('maps list rows: withheld, pending, PASS, FAIL, INCONCLUSIVE, draft', () => {
    expect(
      rowOfSummary(summary({ decision_status: null, decision: null, completeness: null })),
    ).toEqual({
      releaseId: 'rel-1',
      name: 'Web 2026.12',
      state: 'active',
      createdAt: '2026-12-01T00:00:00Z',
      componentCount: 2,
      aggregate: { kind: 'withheld' },
    });
    expect(
      aggregateOfSummary(
        summary({ decision_status: 'pending', decision: null, completeness: null }),
      ),
    ).toEqual({ kind: 'pending' });
    expect(aggregateOfSummary(summary())).toEqual({
      kind: 'stored',
      decision: 'PASS',
      completeness: 'complete',
      passing: true,
      contradicted: false,
    });
    expect(aggregateOfSummary(summary({ decision: 'FAIL', state: 'draft' }))).toEqual({
      kind: 'stored',
      decision: 'FAIL',
      completeness: 'complete',
      passing: false,
      contradicted: false,
    });
    expect(aggregateOfSummary(summary({ decision: 'INCONCLUSIVE' }))).toMatchObject({
      kind: 'stored',
      decision: 'INCONCLUSIVE',
      passing: false,
      contradicted: false,
    });
  });

  it.each([
    ['PASS', 'counted', true, false],
    ['INCONCLUSIVE', 'counted', false, false],
    ['PASS', 'superseded', false, true],
    ['PASS', null, false, true],
  ] as const)(
    'reads a manual-only %s with %s manual evidence by the manual inputs alone',
    (stored, input, passing, contradicted) => {
      const view = releaseViewOf(
        detail(),
        decision({
          decision: stored,
          components: [],
          manual_inputs:
            input === null
              ? []
              : [
                  {
                    manual_run_id: 'm-1',
                    manual_evidence_revision_id: 'r-1',
                    content_hash: 'h',
                    status: input,
                    reasons: [],
                  },
                ],
        }),
      );
      expect(view.components.map((c) => c.evaluation?.status)).toEqual(['manual', 'manual']);
      expect(view.decision?.aggregate).toMatchObject({ passing, contradicted });
    },
  );
});
