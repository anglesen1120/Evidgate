// The releases whose stored decision rests on evidence that is open to late results or no longer the
// run's newest: one per state word, and one carrying all of them.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { ReleaseComponentDecision } from '@evidgate/sdk';

import {
  API,
  bind,
  component,
  evaluated,
  missing,
  release,
  storedDecision,
  WEB,
  WORKER,
  type ReleaseSpec,
} from './fixture-release-parts';

const older = {
  evidence_revision: 1,
  evidence_at: '2026-12-19T08:00:00Z',
} as const;

/** A stored PASS over `web` (current) and `api` carrying `facts`. */
function passWithApi(
  id: string,
  name: string,
  facts: Partial<ReleaseComponentDecision>,
): ReleaseSpec {
  return release(
    id,
    name,
    'active',
    [WEB, API],
    [bind(`run-web-${id}`, 'web'), bind(`run-api-${id}`, 'api')],
    storedDecision(id, {
      verdict: 'PASS',
      completeness: 'complete',
      reasons: [],
      components: [evaluated('web', 'PASS'), evaluated('api', 'PASS', [], facts)],
    }),
  );
}

export const FRESHNESS_RELEASES: readonly ReleaseSpec[] = [
  passWithApi('s805-newer', 'Newer evidence release', {
    ...older,
    evidence_state: 'newer_evidence',
  }),
  passWithApi('s805-not-evaluated', 'Unevaluated evidence release', {
    ...older,
    evidence_state: 'not_evaluated',
  }),
  passWithApi('s805-canceled', 'Canceled run release', {
    ...older,
    evidence_state: 'run_canceled',
  }),
  passWithApi('s805-predates', 'Evidence before build release', {
    ...older,
    evidence_state: 'predates_build',
  }),
  passWithApi('s805-late-open', 'Open late window release', {
    late_until: '2027-01-02T10:00:00Z',
  }),
  release(
    's805-states',
    'Every evidence state release',
    'active',
    [
      WEB,
      API,
      WORKER,
      component('mobile', 'd'),
      component('search', 'e'),
      component('billing', 'f'),
      component('ledger', '1'),
    ],
    [
      bind('run-web-s', 'web'),
      bind('run-api-s', 'api'),
      bind('run-worker-s', 'worker'),
      bind('run-mobile-s', 'mobile'),
      bind('run-search-s', 'search'),
      bind('run-ledger-s', 'ledger'),
    ],
    storedDecision('s805-states', {
      verdict: 'INCONCLUSIVE',
      completeness: 'incomplete',
      reasons: ['component_run_unbound'],
      components: [
        evaluated('web', 'PASS', [], { late_until: '2026-12-31T10:00:00Z' }),
        evaluated('api', 'PASS', [], { ...older, evidence_state: 'newer_evidence' }),
        evaluated('worker', 'PASS', [], { ...older, evidence_state: 'predates_build' }),
        evaluated('mobile', 'FAIL', ['component_failed'], {
          ...older,
          evidence_state: 'run_canceled',
        }),
        evaluated('search', 'PASS', [], {
          evidence_state: 'not_evaluated',
          late_until: '2027-01-02T10:00:00Z',
        }),
        missing('billing'),
        missing('ledger', 'run-ledger-s'),
      ],
    }),
  ),
];
