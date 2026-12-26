// Builders of the release fixture documents, shared by the release fixture corpora.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type {
  ReleaseComponentDecision,
  ReleaseComponentDetail,
  ReleaseDecision,
  ReleaseDetail,
} from '@evidgate/sdk';

export const ENV = '018f0000-0000-7000-8000-00000000e805';
const POLICY = '018f0000-0000-7000-8000-00000000f901';
export const POLICY_HASH = `sha256:${'114a'.repeat(16)}`;

export const digest = (letter: string): string => `sha256:${letter.repeat(64)}`;

export type Verdict = 'PASS' | 'FAIL' | 'INCONCLUSIVE';
type Reason = NonNullable<ReleaseDecision['reasons']>[number];
type ComponentReason = ReleaseComponentDecision['reasons'][number];

export interface ReleaseSpec {
  readonly id: string;
  readonly name: string;
  readonly state: 'draft' | 'active';
  readonly createdAt: string;
  readonly components: readonly ReleaseComponentDetail[];
  readonly boundRuns: ReleaseDetail['bound_runs'];
  readonly decision: ReleaseDecision;
}

export function component(key: string, letter: string, label?: string): ReleaseComponentDetail {
  return {
    component_key: key,
    label: label ?? `${key}-1.4.0`,
    digest: digest(letter),
    environment_revision_id: ENV,
  };
}

/** An evaluated component whose evidence is current unless `facts` says otherwise. */
export function evaluated(
  key: string,
  decision: Verdict,
  reasons: ComponentReason[] = [],
  facts: Partial<ReleaseComponentDecision> = {},
): ReleaseComponentDecision {
  return {
    component_id: key,
    run_id: `run-${key}`,
    evidence_revision: 3,
    status: 'evaluated',
    decision,
    reasons,
    completeness: decision === 'INCONCLUSIVE' ? 'incomplete' : 'complete',
    outcome:
      decision === 'FAIL' ? 'has_failures' : decision === 'PASS' ? 'all_passed' : 'no_results',
    policy_hash: POLICY_HASH,
    evidence_state: 'current',
    evidence_at: '2026-12-20T09:30:00Z',
    late_until: null,
    ...facts,
  };
}

/** A missing component: unbound has no run, a bound-but-undecided one keeps its run id. */
export function missing(key: string, runId: string | null = null): ReleaseComponentDecision {
  return {
    component_id: key,
    run_id: runId,
    evidence_revision: null,
    status: 'missing',
    decision: null,
    reasons: [runId === null ? 'component_run_unbound' : 'component_not_evaluated'],
    completeness: null,
    outcome: null,
    policy_hash: null,
    evidence_state: runId === null ? 'no_run' : 'not_evaluated',
    evidence_at: null,
    late_until: null,
  };
}

export function pendingDecision(id: string): ReleaseDecision {
  return {
    status: 'pending',
    decision: null,
    release_id: id,
    id: null,
    policy_revision_id: null,
    completeness: null,
    reasons: null,
    components: null,
    manual_inputs: null,
    inputs_hash: null,
    created_at: null,
  };
}

export interface StoredDecision {
  readonly verdict: Verdict;
  readonly completeness: 'complete' | 'incomplete';
  readonly reasons: Reason[];
  readonly components: ReleaseComponentDecision[];
  readonly policy?: string;
  readonly manualInputs?: ReleaseDecision['manual_inputs'];
  readonly createdAt?: string;
}

export function storedDecision(id: string, stored: StoredDecision): ReleaseDecision {
  return {
    status: 'aggregated',
    decision: stored.verdict,
    release_id: id,
    id: `decision-${id}`,
    policy_revision_id: stored.policy ?? POLICY,
    completeness: stored.completeness,
    reasons: stored.reasons,
    components: stored.components,
    manual_inputs: stored.manualInputs ?? [],
    inputs_hash: `sha256:${'f0'.repeat(32)}`,
    created_at: stored.createdAt ?? '2026-12-20T10:05:00Z',
  };
}

export function bind(
  runId: string,
  componentKey: string,
  at = '2026-12-20T10:01:00Z',
): ReleaseDetail['bound_runs'][number] {
  return { run_id: runId, component_key: componentKey, bound_at: at };
}

export function release(
  id: string,
  name: string,
  state: 'draft' | 'active',
  components: readonly ReleaseComponentDetail[],
  boundRuns: ReleaseDetail['bound_runs'],
  decision: ReleaseDecision,
  createdAt = '2026-12-20T10:00:00Z',
): ReleaseSpec {
  return { id, name, state, createdAt, components, boundRuns, decision };
}

export const WEB = component('web', 'a');
export const API = component('api', 'b');
export const WORKER = component('worker', 'c');
