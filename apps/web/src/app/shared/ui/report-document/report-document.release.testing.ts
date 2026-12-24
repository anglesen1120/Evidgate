// The release-report members of a snapshot, laid over the base payload of the other parser specs.
import { EXEC, PLAN, TRACE, applyAt, at, basePayload, type Json } from './report-document.testing';

export const SCOPE_NOTE = 'Results are those of the run the stored decision counted.';
export const DECISION_ID = '0f9a1c52-7d0b-4a53-9a55-2f4f2c1f7e11';
export const HOSTILE_KEY = '<img src=x onerror=alert(1)>';
export const HOSTILE_LABEL = '=HYPERLINK("http://evil.example","open")';
export const HOSTILE_CASE = '<script>alert(1)</script>';
export const HOSTILE_REQUIREMENT = '+SUM(1+1) <b>bold</b>';

export const OUTCOMES: readonly (readonly [outcome: string, label: string])[] = [
  ['passed', 'Passed'],
  ['failed', 'Failed'],
  ['timed_out', 'Timed out'],
  ['error', 'Error'],
  ['blocked', 'Blocked'],
  ['skipped', 'Skipped'],
  ['flaky', 'Flaky'],
  ['unknown', 'Unknown'],
  ['no_result', 'No result'],
];

const LABELS = {
  component: 'Component',
  label: 'Label',
  digest: 'Digest',
  run: 'Run',
  revision: 'Evidence revision',
  decision: 'Decision',
  reasons: 'Reasons',
  case: 'Case',
  outcome: 'Outcome',
  requirement: 'Requirement',
  total_cases: 'Total cases',
  not_linked: 'Not linked to a requirement',
};

function caseOf(id: string, name: string, outcome: string, label: string): Json {
  return { id, name, outcome, outcome_label: label };
}

function countedComponent(): Json {
  const shared = caseOf('c-0', 'Signs in', 'passed', 'Passed');
  return {
    key: HOSTILE_KEY,
    label: HOSTILE_LABEL,
    digest: 'sha256:abc',
    run: {
      state: 'counted',
      run_id: 'run-1',
      evidence_revision: 3,
      decision: 'FAIL',
      reasons: ['A required test failed (required_test_failed)', 'scope_narrow'],
    },
    total_cases: 10,
    counts: OUTCOMES.map(([key, label]) => ({ key, label, count: key === 'passed' ? 2 : 1 })),
    groups: [
      {
        requirement: { id: 'r-1', ref: 'REQ-1', title: 'Login works', version_no: 2 },
        count: OUTCOMES.length,
        cases: OUTCOMES.map(([outcome, label], index) =>
          index === 0 ? shared : caseOf(`c-${index}`, `Case ${outcome}`, outcome, label),
        ),
      },
      {
        requirement: { id: 'r-2', ref: null, title: HOSTILE_REQUIREMENT, version_no: 1 },
        count: 1,
        cases: [shared],
      },
      {
        requirement: null,
        label: LABELS.not_linked,
        count: 1,
        cases: [caseOf('c-9', HOSTILE_CASE, 'failed', 'Failed')],
      },
    ],
  };
}

function uncountedComponent(): Json {
  return {
    key: 'worker',
    label: null,
    digest: null,
    run: {
      state: 'none',
      note: 'No run was counted for this component',
      reasons: ['No run (no_run)'],
    },
    total_cases: 0,
    counts: [],
    groups: [],
  };
}

export function automatedData(): Json {
  return structuredClone({
    title: 'Automated results',
    scope_note: SCOPE_NOTE,
    labels: LABELS,
    components: [countedComponent(), uncountedComponent()],
  });
}

/** The base payload with every member a release report adds. */
export function releasePayload(): Json {
  const payload = basePayload();
  applyAt(payload, at(...PLAN, 'scope_note'), SCOPE_NOTE);
  applyAt(payload, at(...TRACE, 'scope_note'), SCOPE_NOTE);
  applyAt(payload, at(...EXEC, 'release_decision', 'decision_id'), DECISION_ID);
  applyAt(payload, at(...EXEC, 'release_decision', 'decision_id_label'), 'Decision ID');
  (payload['sections'] as Json[]).push({ id: 'automated_results', data: automatedData() });
  return payload;
}
