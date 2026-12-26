import type { ReleaseDecision, ReleaseDetail, ReleaseSummary } from '@evidgate/sdk';

export type Verdict = 'PASS' | 'FAIL' | 'INCONCLUSIVE';

export type ReleaseReason = NonNullable<ReleaseDecision['reasons']>[number];

type ServedComponent = NonNullable<ReleaseDecision['components']>[number];

type ServedState = ServedComponent['evidence_state'];

/**
 * The server's closed word for whether a component's evidence still is the run's newest, or
 * `unknown` when none of its words was served: that is never read as current.
 */
export type EvidenceState = ServedState | 'unknown';

const SERVED_STATES: Readonly<Record<ServedState, true>> = {
  current: true,
  newer_evidence: true,
  not_evaluated: true,
  run_canceled: true,
  predates_build: true,
  no_run: true,
};

/**
 * The stored aggregate as the screen may show it. `contradicted` marks a stored PASS that the
 * served components do not back; it is never rendered as a pass, whatever the stored value says.
 */
export type AggregateView =
  /** List only: the caller lacks `decision:read`, so nothing is known about the decision. */
  | { readonly kind: 'withheld' }
  | { readonly kind: 'pending' }
  | {
      readonly kind: 'stored';
      readonly decision: Verdict;
      readonly completeness: 'complete' | 'incomplete';
      readonly passing: boolean;
      readonly contradicted: boolean;
    };

export interface ReleaseRow {
  readonly releaseId: string;
  readonly name: string;
  readonly state: 'draft' | 'active';
  readonly createdAt: string;
  readonly componentCount: number;
  readonly aggregate: AggregateView;
}

export interface BoundRunView {
  readonly runId: string;
  readonly boundAt: string;
}

export interface ComponentEvaluationView {
  /** `manual`: the decision was aggregated from manual evidence alone and names no component. */
  readonly status: 'evaluated' | 'missing' | 'manual';
  readonly runId: string | null;
  readonly evidenceRevision: number | null;
  readonly decision: Verdict | null;
  readonly reasons: readonly ReleaseReason[];
  /** Completeness, outcome and policy hash of the evaluation the stored decision used. */
  readonly completeness: ServedComponent['completeness'];
  readonly outcome: ServedComponent['outcome'];
  readonly policyHash: string | null;
  readonly evidenceState: EvidenceState;
  /** When the used evidence revision was frozen. */
  readonly evidenceAt: string | null;
  /** End of the window in which the run still accepts late results; null when none is open. */
  readonly lateUntil: string | null;
}

export interface ComponentView {
  readonly componentKey: string;
  readonly label: string | null;
  readonly digest: string | null;
  readonly environmentRevisionId: string | null;
  /** No digest was declared, so there is no build to match a run against. */
  readonly labelOnly: boolean;
  readonly boundRuns: readonly BoundRunView[];
  /** Null while the release is pending, or when the decision could not be read. */
  readonly evaluation: ComponentEvaluationView | null;
}

export interface ReleaseHeaderView {
  readonly releaseId: string;
  readonly name: string;
  readonly state: 'draft' | 'active';
  readonly version: number;
  readonly createdAt: string;
  readonly createdBy: string;
}

export interface ManualInputView {
  readonly manualRunId: string;
  readonly revisionId: string;
  readonly status: 'counted' | 'superseded' | 'mismatch';
  readonly reasons: readonly ReleaseReason[];
}

export interface DecisionView {
  readonly aggregate: AggregateView;
  readonly reasons: readonly ReleaseReason[];
  readonly policyRevisionId: string | null;
  /** When the stored decision was written; null while pending. */
  readonly evaluatedAt: string | null;
  readonly decisionId: string | null;
  readonly manualInputs: readonly ManualInputView[];
}

export interface ReleaseView {
  readonly header: ReleaseHeaderView;
  readonly components: readonly ComponentView[];
  /** Components with at least one bound run. */
  readonly boundComponents: number;
  /** Null when the decision was not read (forbidden, failed or not loaded yet). */
  readonly decision: DecisionView | null;
}

const NO_REASONS: readonly ReleaseReason[] = [];

function storedAggregate(
  decision: Verdict,
  completeness: 'complete' | 'incomplete',
  backed: boolean,
): AggregateView {
  const passing = decision === 'PASS' && completeness === 'complete' && backed;
  return {
    kind: 'stored',
    decision,
    completeness,
    passing,
    contradicted: decision === 'PASS' && !passing,
  };
}

/**
 * The aggregate one list row carries. The list serves no per-component outcome, so only the
 * stored value and its completeness are known; three nulls mean the caller may not read decisions.
 */
export function aggregateOfSummary(summary: ReleaseSummary): AggregateView {
  if (summary.decision_status === null) return { kind: 'withheld' };
  if (summary.decision_status === 'pending' || summary.decision === null)
    return { kind: 'pending' };
  return storedAggregate(summary.decision, summary.completeness ?? 'incomplete', true);
}

export function rowOfSummary(summary: ReleaseSummary): ReleaseRow {
  return {
    releaseId: summary.release_id,
    name: summary.name,
    state: summary.state,
    createdAt: summary.created_at,
    componentCount: summary.component_count,
    aggregate: aggregateOfSummary(summary),
  };
}

function evaluationOf(served: ServedComponent): ComponentEvaluationView {
  return {
    status: served.status === 'evaluated' && served.decision !== null ? 'evaluated' : 'missing',
    runId: served.run_id,
    evidenceRevision: served.evidence_revision,
    decision: served.decision,
    reasons: served.reasons,
    completeness: served.completeness,
    outcome: served.outcome,
    policyHash: served.policy_hash,
    evidenceState: Object.hasOwn(SERVED_STATES, served.evidence_state)
      ? served.evidence_state
      : 'unknown',
    evidenceAt: served.evidence_at,
    lateUntil: served.late_until,
  };
}

/** A component the stored decision does not name has no evaluation: it counts as missing. */
const UNCOVERED: ComponentEvaluationView = {
  status: 'missing',
  runId: null,
  evidenceRevision: null,
  decision: null,
  reasons: NO_REASONS,
  completeness: null,
  outcome: null,
  policyHash: null,
  evidenceState: 'no_run',
  evidenceAt: null,
  lateUntil: null,
};

const NOT_JUDGED: ComponentEvaluationView = { ...UNCOVERED, status: 'manual' };

function componentsOf(
  release: ReleaseDetail,
  decision: ReleaseDecision | null,
): readonly ComponentView[] {
  const runsByKey = new Map<string, BoundRunView[]>();
  for (const binding of release.bound_runs) {
    const runs = runsByKey.get(binding.component_key) ?? [];
    runs.push({ runId: binding.run_id, boundAt: binding.bound_at });
    runsByKey.set(binding.component_key, runs);
  }
  const aggregated = decision !== null && decision.status === 'aggregated';
  const served = new Map((decision?.components ?? []).map((c) => [c.component_id, c] as const));
  // A manual-only policy stores no component entry; automated and combined ones name each one.
  const unnamed = served.size === 0 ? NOT_JUDGED : UNCOVERED;
  return release.components.map((component) => {
    const entry = served.get(component.component_key);
    return {
      componentKey: component.component_key,
      label: component.label ?? null,
      digest: component.digest ?? null,
      environmentRevisionId: component.environment_revision_id ?? null,
      labelOnly: component.digest == null,
      boundRuns: runsByKey.get(component.component_key) ?? [],
      evaluation: !aggregated ? null : entry === undefined ? unnamed : evaluationOf(entry),
    };
  });
}

function decisionViewOf(
  decision: ReleaseDecision,
  components: readonly ComponentView[],
): DecisionView {
  const manualInputs = (decision.manual_inputs ?? []).map((input) => ({
    manualRunId: input.manual_run_id,
    revisionId: input.manual_evidence_revision_id,
    status: input.status,
    reasons: input.reasons,
  }));
  if (decision.status === 'pending' || decision.decision === null) {
    return {
      aggregate: { kind: 'pending' },
      reasons: NO_REASONS,
      policyRevisionId: null,
      evaluatedAt: null,
      decisionId: null,
      manualInputs,
    };
  }
  // PASS needs a complete decision that either rests on counted manual evidence alone, or names
  // every component and evaluated each of them.
  const backed = components.some((c) => c.evaluation?.status === 'manual')
    ? manualInputs.some((input) => input.status === 'counted')
    : components.every((c) => c.evaluation?.status === 'evaluated') &&
      (decision.components ?? []).every((c) => evaluationOf(c).status === 'evaluated');
  return {
    aggregate: storedAggregate(decision.decision, decision.completeness ?? 'incomplete', backed),
    reasons: decision.reasons ?? NO_REASONS,
    policyRevisionId: decision.policy_revision_id,
    evaluatedAt: decision.created_at,
    decisionId: decision.id,
    manualInputs,
  };
}

/** The release with whatever the two independent reads returned; a missing read is `null`. */
export function releaseViewOf(
  release: ReleaseDetail,
  decision: ReleaseDecision | null,
): ReleaseView {
  const components = componentsOf(release, decision);
  return {
    header: {
      releaseId: release.release_id,
      name: release.name,
      state: release.state,
      version: release.version,
      createdAt: release.created_at,
      createdBy: release.created_by,
    },
    components,
    boundComponents: components.filter((c) => c.boundRuns.length > 0).length,
    decision: decision === null ? null : decisionViewOf(decision, components),
  };
}
