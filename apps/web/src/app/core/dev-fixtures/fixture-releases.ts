// The release fixture scenario: one synthetic project of releases behind the list, release and
// decision reads, with every screen state reachable by release id or by the operation's variant.
// Only the corpus ids are answered, plus a pending decision for each release the run corpus links
// to; anything else falls through to the rest of the backend.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { ReleaseDetail, ReleasePage, ReleaseSummary } from '@evidgate/sdk';
import { findFixtureEntryById, type FixtureEntry } from './fixture-catalog';
import {
  ACTOR,
  pendingDecision,
  PROJECT,
  RELEASE_BY_ID,
  type ReleaseSpec,
} from './fixture-release-corpus';
import { answer } from './fixture-requirement-seed';
import { newUuid } from '../http/random-id';
import { DEFAULT_FIXTURE_VARIANT } from './fixture-toggles';
import { queryParameter } from './fixture-routes';

const PAGE_TWO_CURSOR = 's805-list-page-2';

const DEFAULT_LIST_IDS = [
  's805-pass',
  's805-fail',
  's805-inconclusive',
  's805-pending',
  's805-long',
  's805-draft',
  's805-multirun',
];
const PAGE_ONE_IDS = ['s805-pass', 's805-fail', 's805-inconclusive'];
const PAGE_TWO_IDS = ['s805-pending', 's805-draft'];

function summaryOf(spec: ReleaseSpec, withheld: boolean): ReleaseSummary {
  const decision = spec.decision;
  return {
    release_id: spec.id,
    name: spec.name,
    state: spec.state,
    created_at: spec.createdAt,
    component_count: spec.components.length,
    decision_status: withheld ? null : decision.status,
    decision: withheld ? null : decision.decision,
    completeness: withheld ? null : decision.completeness,
  };
}

function pageOf(ids: readonly string[], nextCursor: string | null, withheld = false): ReleasePage {
  return {
    items: ids.flatMap((id) => {
      const spec = RELEASE_BY_ID.get(id);
      return spec === undefined ? [] : [summaryOf(spec, withheld)];
    }),
    next_cursor: nextCursor,
  };
}

function detailOf(spec: ReleaseSpec): ReleaseDetail {
  return {
    release_id: spec.id,
    project_id: PROJECT,
    name: spec.name,
    state: spec.state,
    created_by: ACTOR,
    created_at: spec.createdAt,
    version: spec.state === 'active' ? 2 : 1,
    components: [...spec.components],
    bound_runs: [...spec.boundRuns],
  };
}

type RefusalVariant = 'unauthorized' | 'forbidden' | 'not-found' | 'rate-limited' | 'unavailable';

function refusalFor(
  request: HttpRequest<unknown>,
  operation: string,
  variant: RefusalVariant,
  forbiddenMessage: string,
): FixtureEntry {
  const requestId = request.headers.get('X-Request-Id') ?? newUuid();
  const statuses: Record<
    RefusalVariant,
    {
      status: number;
      code: string;
      message: string;
      headers: Record<string, string>;
      retryable: boolean;
    }
  > = {
    unauthorized: {
      status: 401,
      code: 'unauthenticated',
      message: 'Your session has expired; sign in again.',
      headers: {},
      retryable: false,
    },
    forbidden: {
      status: 403,
      code: 'forbidden',
      message: forbiddenMessage,
      headers: {},
      retryable: false,
    },
    'not-found': {
      status: 404,
      code: 'not_found',
      message: 'The release was not found.',
      headers: {},
      retryable: false,
    },
    'rate-limited': {
      status: 429,
      code: 'rate_limited',
      message: 'Too many requests; retry after 30 seconds.',
      headers: { 'Retry-After': '30' },
      retryable: true,
    },
    unavailable: {
      status: 503,
      code: 'unavailable',
      message: 'The service is busy; retry after 15 seconds.',
      headers: { 'Retry-After': '15' },
      retryable: true,
    },
  };
  const picked = statuses[variant];
  return answer(
    operation,
    {
      error: {
        code: picked.code,
        message: picked.message,
        request_id: requestId,
        retryable: picked.retryable,
      },
    },
    { status: picked.status, headers: { 'X-Request-Id': requestId, ...picked.headers } },
  );
}

function isRefusalVariant(value: string): value is RefusalVariant {
  return ['unauthorized', 'forbidden', 'not-found', 'rate-limited', 'unavailable'].includes(value);
}

const LIST_FORBIDDEN = 'run:read is required to read the releases of this project.';
const RELEASE_FORBIDDEN = 'run:read is required to read this release.';
const DECISION_FORBIDDEN = 'decision:read is required to read this release decision.';

export class ReleasesFixtureScenario {
  entry(
    request: HttpRequest<unknown>,
    relativePath: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    if (request.method !== 'GET') return undefined;
    const list = /^\/projects\/([^/]+)\/releases$/.exec(relativePath);
    if (list?.[1]) return this.list(request, variantFor('listReleases'));
    const decision = /^\/releases\/([^/]+)\/decision$/.exec(relativePath);
    if (decision?.[1]) return this.decision(request, decision[1], variantFor('getReleaseDecision'));
    const one = /^\/releases\/([^/]+)$/.exec(relativePath);
    if (one?.[1]) return this.release(request, one[1], variantFor('getRelease'));
    return undefined;
  }

  private list(request: HttpRequest<unknown>, variant: string): FixtureEntry | undefined {
    if (isRefusalVariant(variant)) {
      return refusalFor(request, 'listReleases', variant, LIST_FORBIDDEN);
    }
    switch (variant) {
      case DEFAULT_FIXTURE_VARIANT:
        return answer('listReleases', pageOf(DEFAULT_LIST_IDS, null));
      case 'empty':
        return answer('listReleases', pageOf([], null));
      case 'withheld':
        return answer('listReleases', pageOf(DEFAULT_LIST_IDS, null, true));
      case 'two-pages': {
        const cursor = queryParameter(request.urlWithParams, 'cursor');
        return cursor === PAGE_TWO_CURSOR
          ? answer('listReleases', pageOf(PAGE_TWO_IDS, null))
          : answer('listReleases', pageOf(PAGE_ONE_IDS, PAGE_TWO_CURSOR));
      }
      default:
        return undefined;
    }
  }

  private release(
    request: HttpRequest<unknown>,
    releaseId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const spec = RELEASE_BY_ID.get(releaseId);
    if (spec === undefined) return undefined;
    if (isRefusalVariant(variant)) {
      return refusalFor(request, 'getRelease', variant, RELEASE_FORBIDDEN);
    }
    if (variant !== DEFAULT_FIXTURE_VARIANT) return undefined;
    return answer('getRelease', detailOf(spec));
  }

  private decision(
    request: HttpRequest<unknown>,
    releaseId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const spec = RELEASE_BY_ID.get(releaseId);
    // A release the run corpus links to has its detail there and no stored decision: pending.
    if (
      spec === undefined &&
      findFixtureEntryById('getRelease', releaseId, 'release_id') === undefined
    ) {
      return undefined;
    }
    if (isRefusalVariant(variant)) {
      return refusalFor(request, 'getReleaseDecision', variant, DECISION_FORBIDDEN);
    }
    if (variant !== DEFAULT_FIXTURE_VARIANT) return undefined;
    return answer('getReleaseDecision', spec?.decision ?? pendingDecision(releaseId));
  }
}
