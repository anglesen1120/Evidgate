// The releases a manual run of the Storefront project may take, listed for the manual-run review
// sessions only: every other session keeps the release corpus, and so does a toggled variant.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { ReleaseSummary } from '@evidgate/sdk';

import type { FixtureEntry } from './fixture-catalog';
import { RELEASE_BINDINGS } from './fixture-catalog-release-rows';
import { reply, type VariantFor } from './fixture-manual-run-answers';
import { MANUAL_RELEASE_DRAFT, MANUAL_RUN_PROJECT } from './fixture-manual-run-seed';
import { DEFAULT_FIXTURE_VARIANT } from './fixture-toggles';

function summary(id: string, name: string, state: ReleaseSummary['state']): ReleaseSummary {
  return {
    release_id: id,
    name,
    state,
    created_at: '2026-11-01T00:00:00Z',
    component_count: 1,
    decision_status: null,
    decision: null,
    completeness: null,
  };
}

export function manualRunReleaseList(
  request: HttpRequest<unknown>,
  path: string,
  variantFor: VariantFor,
): FixtureEntry | undefined {
  if (request.method !== 'GET' || path !== `/projects/${MANUAL_RUN_PROJECT}/releases`) {
    return undefined;
  }
  if (!variantFor('listPermissions').startsWith('manual-run')) return undefined;
  if (variantFor('listReleases') !== DEFAULT_FIXTURE_VARIANT) return undefined;
  return reply(request, 'listReleases', {
    items: [
      ...RELEASE_BINDINGS.map((entry) => summary(entry.release_id, entry.release_name, 'active')),
      summary(MANUAL_RELEASE_DRAFT, 'Storefront 2026.12 draft candidate', 'draft'),
    ],
    next_cursor: null,
  });
}
