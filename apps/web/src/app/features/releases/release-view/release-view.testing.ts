// Served shapes for the release screens' specs: `web` and `api` are bound and evaluated.

import type { ReleaseDecision, ReleaseDetail } from '@evidgate/sdk';

import { ApiRequestError, type ApiError } from '../../../core/http/api-error';

export const DIGEST = `sha256:${'a'.repeat(64)}`;

export function releaseDetail(patch: Partial<ReleaseDetail> = {}): ReleaseDetail {
  return {
    release_id: 'rel-1',
    project_id: 'p-1',
    name: 'Storefront 2.18',
    state: 'active',
    created_by: 'user:1',
    created_at: '2026-12-01T00:00:00Z',
    version: 1,
    components: [
      { component_key: 'web', digest: DIGEST },
      { component_key: 'api', digest: DIGEST },
    ],
    bound_runs: [
      { run_id: 'run-web-1', component_key: 'web', bound_at: '2026-12-01T00:00:01Z' },
      { run_id: 'run-api-1', component_key: 'api', bound_at: '2026-12-01T00:00:02Z' },
    ],
    ...patch,
  };
}

type ServedComponent = NonNullable<ReleaseDecision['components']>[number];

export function evaluated(key: string, patch: Partial<ServedComponent> = {}): ServedComponent {
  return {
    component_id: key,
    run_id: `run-${key}-1`,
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
    ...patch,
  };
}

export function missing(key: string, patch: Partial<ServedComponent> = {}): ServedComponent {
  return {
    component_id: key,
    run_id: null,
    evidence_revision: null,
    status: 'missing',
    decision: null,
    reasons: ['component_run_unbound'],
    completeness: null,
    outcome: null,
    policy_hash: null,
    evidence_state: 'no_run',
    evidence_at: null,
    late_until: null,
    ...patch,
  };
}

export function releaseDecision(patch: Partial<ReleaseDecision> = {}): ReleaseDecision {
  return {
    status: 'aggregated',
    decision: 'PASS',
    release_id: 'rel-1',
    id: 'dec-1',
    policy_revision_id: 'pr-12',
    completeness: 'complete',
    reasons: [],
    components: [evaluated('web'), evaluated('api')],
    manual_inputs: [],
    inputs_hash: 'h',
    created_at: '2026-12-01T00:01:00Z',
    ...patch,
  };
}

export function refusal(
  kind: ApiError['kind'],
  status: number,
  patch: Partial<ApiError> = {},
): ApiRequestError {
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
