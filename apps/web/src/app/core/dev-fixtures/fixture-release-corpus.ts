// The releases the release fixture scenario serves: each screen state has an `s805-*` release id.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { ReleaseComponentDetail } from '@evidgate/sdk';

import { FRESHNESS_RELEASES } from './fixture-release-freshness';
import {
  API,
  bind,
  digest,
  ENV,
  evaluated,
  missing,
  pendingDecision,
  release,
  storedDecision,
  WEB,
  WORKER,
  type ReleaseSpec,
  type Verdict,
} from './fixture-release-parts';

export { pendingDecision, type ReleaseSpec };

export const PROJECT = '018f0000-0000-7000-8000-00000000f805';
export const ACTOR = 'user:018f0000-0000-7000-8000-000000000001';
const OTHER_POLICY = '018f0000-0000-7000-8000-00000000f902';
const OTHER_POLICY_HASH = `sha256:${'9c2f'.repeat(16)}`;

function largeRelease(id: string, verdict: Verdict): ReleaseSpec {
  const components: ReleaseComponentDetail[] = Array.from({ length: 100 }, (_, index) => {
    const key = `component-${String(index + 1).padStart(3, '0')}-${'long-component-key-'.repeat(2)}`;
    return {
      component_key: key,
      label: `build-${index + 1}-${'long-build-label-'.repeat(3)}`,
      digest: digest(((index % 10) + 10).toString(16)),
      environment_revision_id: ENV,
    };
  });
  const boundRuns = components
    .slice(0, 99)
    .map((entry, index) =>
      bind(
        `run-s805-${index + 1}`,
        entry.component_key,
        new Date(Date.parse('2026-12-20T10:01:00Z') + index * 1000).toISOString(),
      ),
    );
  const decisions = components.map((entry, index) => {
    if (index === 99) return missing(entry.component_key);
    return evaluated(
      entry.component_key,
      index === 0 && verdict === 'FAIL' ? 'FAIL' : 'PASS',
      index === 0 && verdict === 'FAIL' ? ['component_failed'] : [],
    );
  });
  return release(
    id,
    `Storefront ${verdict} release ${'with-a-long-release-name-'.repeat(4)}`.trim(),
    'active',
    components,
    boundRuns,
    storedDecision(id, {
      verdict,
      completeness: verdict === 'INCONCLUSIVE' ? 'incomplete' : 'complete',
      reasons:
        verdict === 'FAIL'
          ? ['component_failed']
          : verdict === 'INCONCLUSIVE'
            ? ['component_run_unbound']
            : [],
      components: decisions,
    }),
  );
}

const RAW_RELEASES: readonly ReleaseSpec[] = [
  release(
    's805-pass',
    'Storefront 2026.12',
    'active',
    [WEB, API],
    [bind('run-web-1', 'web'), bind('run-api-1', 'api')],
    storedDecision('s805-pass', {
      verdict: 'PASS',
      completeness: 'complete',
      reasons: [],
      components: [evaluated('web', 'PASS'), evaluated('api', 'PASS')],
    }),
  ),
  release(
    's805-fail',
    'API 2026.12',
    'active',
    [WEB, API],
    [bind('run-web-2', 'web'), bind('run-api-2', 'api')],
    storedDecision('s805-fail', {
      verdict: 'FAIL',
      completeness: 'complete',
      reasons: ['component_failed'],
      components: [evaluated('web', 'FAIL', ['component_failed']), evaluated('api', 'PASS')],
    }),
  ),
  release(
    's805-inconclusive',
    'Worker 2026.12',
    'active',
    [WEB, API],
    [bind('run-web-3', 'web'), bind('run-api-3', 'api')],
    storedDecision('s805-inconclusive', {
      verdict: 'INCONCLUSIVE',
      completeness: 'incomplete',
      reasons: ['component_inconclusive'],
      components: [
        evaluated('web', 'PASS'),
        evaluated('api', 'INCONCLUSIVE', ['component_inconclusive']),
      ],
    }),
  ),
  // A `release_evidence: manual` policy: the aggregate names no component.
  release(
    's805-manual',
    'Manual evidence release',
    'active',
    [WEB, API],
    [bind('run-web-12', 'web')],
    storedDecision('s805-manual', {
      verdict: 'PASS',
      completeness: 'complete',
      reasons: [],
      components: [],
      manualInputs: [
        {
          manual_run_id: 'manual-run-s805-2',
          manual_evidence_revision_id: 'manual-evidence-revision-s805-2',
          content_hash: `sha256:${'e2'.repeat(32)}`,
          status: 'counted',
          reasons: [],
        },
      ],
    }),
  ),
  release(
    's805-pending',
    'Checkout 2027.01',
    'active',
    [WEB, API],
    [],
    pendingDecision('s805-pending'),
  ),
  release('s805-none', 'Empty draft release', 'draft', [], [], pendingDecision('s805-none')),
  release(
    's805-partial',
    'Partial snapshot release',
    'active',
    [WEB, API, WORKER],
    [bind('run-web-4', 'web')],
    storedDecision('s805-partial', {
      verdict: 'INCONCLUSIVE',
      completeness: 'incomplete',
      reasons: ['component_run_unbound'],
      components: [evaluated('web', 'PASS'), missing('api'), missing('worker')],
    }),
  ),
  release(
    's805-stale',
    'Stale digest release',
    'active',
    [WEB, API],
    [bind('run-web-5', 'web'), bind('run-api-5', 'api')],
    storedDecision('s805-stale', {
      verdict: 'FAIL',
      completeness: 'complete',
      reasons: ['component_digest_mismatch'],
      components: [
        evaluated('web', 'FAIL', ['component_digest_mismatch']),
        evaluated('api', 'PASS'),
      ],
    }),
  ),
  release(
    's805-missing-pass',
    'Stored PASS with a missing component',
    'active',
    [WEB, WORKER],
    [bind('run-web-6', 'web')],
    storedDecision('s805-missing-pass', {
      verdict: 'PASS',
      completeness: 'complete',
      reasons: [],
      components: [evaluated('web', 'PASS'), missing('worker')],
    }),
  ),
  release(
    's805-missing-fail',
    'Stored FAIL with a missing component',
    'active',
    [WEB, WORKER],
    [bind('run-web-7', 'web')],
    storedDecision('s805-missing-fail', {
      verdict: 'FAIL',
      completeness: 'complete',
      reasons: ['component_failed'],
      components: [evaluated('web', 'FAIL', ['component_failed']), missing('worker')],
    }),
  ),
  release(
    's805-missing-inconclusive',
    'Stored INCONCLUSIVE with a missing component',
    'active',
    [WEB, WORKER],
    [bind('run-web-8', 'web')],
    storedDecision('s805-missing-inconclusive', {
      verdict: 'INCONCLUSIVE',
      completeness: 'incomplete',
      reasons: ['component_run_unbound'],
      components: [evaluated('web', 'PASS'), missing('worker')],
    }),
  ),
  release(
    's805-label',
    'Label-only component release',
    'active',
    [WEB, { component_key: 'mobile', label: 'nightly-build-label-only' }],
    [bind('run-web-9', 'web')],
    storedDecision('s805-label', {
      verdict: 'INCONCLUSIVE',
      completeness: 'incomplete',
      reasons: ['component_run_unbound'],
      components: [evaluated('web', 'PASS'), missing('mobile')],
    }),
  ),
  release(
    's805-mixed',
    'Mixed policy revisions release',
    'active',
    [WEB, API],
    [bind('run-web-10', 'web'), bind('run-api-10', 'api')],
    storedDecision('s805-mixed', {
      verdict: 'FAIL',
      completeness: 'complete',
      reasons: ['mixed_policy_revisions', 'component_failed'],
      components: [
        evaluated('web', 'FAIL', ['component_failed']),
        evaluated('api', 'PASS', [], { policy_hash: OTHER_POLICY_HASH }),
      ],
      policy: OTHER_POLICY,
      manualInputs: [
        {
          manual_run_id: 'manual-run-s805-1',
          manual_evidence_revision_id: 'manual-evidence-revision-s805-1',
          content_hash: `sha256:${'e1'.repeat(32)}`,
          status: 'counted',
          reasons: [],
        },
      ],
    }),
  ),
  release(
    's805-multirun',
    'Several bound runs per component',
    'active',
    [WEB, WORKER],
    [
      bind('run-web-11a', 'web', '2026-12-20T10:01:00Z'),
      bind('run-web-11b', 'web', '2026-12-20T10:02:00Z'),
      bind('run-web-11c', 'web', '2026-12-20T10:03:00Z'),
      bind('run-worker-11', 'worker', '2026-12-20T10:04:00Z'),
    ],
    storedDecision('s805-multirun', {
      verdict: 'PASS',
      completeness: 'complete',
      reasons: [],
      components: [evaluated('web', 'PASS'), evaluated('worker', 'PASS')],
    }),
  ),
  largeRelease('s805-100-pass', 'PASS'),
  largeRelease('s805-100-fail', 'FAIL'),
  largeRelease('s805-100-inconclusive', 'INCONCLUSIVE'),
  release(
    's805-long',
    `Storefront release ${'with-an-extremely-long-name-'.repeat(10)}`.trim(),
    'draft',
    [WEB],
    [],
    pendingDecision('s805-long'),
  ),
  release('s805-draft', 'API 2027.01 draft', 'draft', [API], [], pendingDecision('s805-draft')),
];

/** Every evaluated component's run is one of its bound runs (the last one when several are bound). */
function alignRunIds(spec: ReleaseSpec): ReleaseSpec {
  const lastRun = new Map<string, string>();
  for (const binding of spec.boundRuns) lastRun.set(binding.component_key, binding.run_id);
  const components =
    spec.decision.components?.map((entry) => {
      if (entry.status !== 'evaluated') return entry;
      const bound = lastRun.get(entry.component_id);
      return bound === undefined ? entry : { ...entry, run_id: bound };
    }) ?? null;
  return { ...spec, decision: { ...spec.decision, components } };
}

const RELEASES: readonly ReleaseSpec[] = [...RAW_RELEASES, ...FRESHNESS_RELEASES].map(alignRunIds);

export const RELEASE_BY_ID = new Map(RELEASES.map((entry) => [entry.id, entry] as const));
