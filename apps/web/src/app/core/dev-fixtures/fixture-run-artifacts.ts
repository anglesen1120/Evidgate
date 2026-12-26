// The files of the run-detail run, computed here like the report comparison states. A review picks
// them with `?fixture.variant.listRunArtifacts=` (`ok`, `no-right`, `unavailable`, `paged`, `empty`,
// `forbidden`, `error`) and `…getArtifactDownloadUrl=` (`ok`, `no-view`, `forbidden`, `error`).

import type { HttpRequest } from '@angular/common/http';
import type { RunArtifact } from '@evidgate/sdk';

import runAttempts from '../../../../../../fixtures/web-api/run-attempts/input.json';
import runDetail from '../../../../../../fixtures/web-api/run-detail/input.json';
import type { FixtureEntry } from './fixture-catalog-entries';
import { queryParameter } from './fixture-routes';

/** Served by no network: a browser spec answers them itself. */
export const RUN_FILE_DOWNLOAD_URL = 'https://storage.fixture.test/run-file';
export const RUN_FILE_VIEW_URL = 'https://viewer.fixture.test/open';

const ID_PREFIX = '018f0000-0000-7000-8000-00000000f1';
const FIRST_ATTEMPT = runAttempts.body.items[0]!;

function file(suffix: string, facts: Partial<RunArtifact>): RunArtifact {
  return {
    artifact_id: `${ID_PREFIX}${suffix}`,
    kind: 'trace',
    media_type: 'application/zip',
    bytes: 2_483_200,
    state: 'ready',
    sensitivity: 'normal',
    content_gated: false,
    execution_key: FIRST_ATTEMPT.execution_key,
    attempt_no: FIRST_ATTEMPT.attempt_no,
    created_at: '2026-10-20T08:05:00Z',
    view: 'trace',
    unavailable_reason: null,
    ...facts,
  };
}

const RUN_LEVEL = { execution_key: null, attempt_no: null } as const;

const FILES: readonly RunArtifact[] = [
  file('01', {}),
  file('02', {
    ...RUN_LEVEL,
    kind: 'raw_report',
    media_type: 'text/html',
    bytes: 812_000,
    view: 'report',
  }),
  file('03', { kind: 'screenshot', media_type: 'image/png', bytes: 184_320, view: null }),
  file('04', { kind: 'video', media_type: 'video/webm', sensitivity: 'sensitive', view: null }),
];

/** What a caller without the right to sensitive content is told about the same files. */
const WITHOUT_RIGHT: readonly RunArtifact[] = [
  file('01', { sensitivity: 'sensitive', content_gated: true, bytes: null }),
  file('02', {
    ...RUN_LEVEL,
    kind: 'raw_report',
    media_type: 'text/html',
    bytes: null,
    view: 'report',
    sensitivity: 'sensitive',
    content_gated: true,
  }),
  FILES[2]!,
];

const UNAVAILABLE: readonly RunArtifact[] = [
  file('11', { state: 'pending_upload', view: null, unavailable_reason: 'not_ready' }),
  file('12', { state: 'rejected', view: null, unavailable_reason: 'rejected' }),
  file('13', { state: 'ready', view: null, unavailable_reason: 'flagged' }),
  file('14', { state: 'deleted', view: null, unavailable_reason: 'deleted' }),
];

const LISTS: Readonly<Record<string, readonly RunArtifact[]>> = {
  ok: FILES,
  paged: FILES,
  'no-right': WITHOUT_RIGHT,
  unavailable: UNAVAILABLE,
  empty: [],
};

const KNOWN_IDS = new Set(
  [...FILES, ...WITHOUT_RIGHT, ...UNAVAILABLE].map((item) => item.artifact_id),
);

function entry(operation: string, variant: string, status: number, body: unknown): FixtureEntry {
  return {
    name: `${operation}-${variant}`,
    document: { operation_id: operation, variant, status, headers: {}, latency_ms: 0, body },
  };
}

function refusal(operation: string, variant: string): FixtureEntry {
  const denied = variant === 'forbidden';
  return entry(operation, variant, denied ? 403 : 503, {
    error: {
      code: denied ? 'sensitivity_forbidden' : 'service_unavailable',
      message: denied ? 'Access to this file is not permitted' : 'The service is unavailable',
      request_id: `${ID_PREFIX}99`,
      retryable: !denied,
      details: [],
    },
  });
}

function fileList(request: HttpRequest<unknown>, variant: string): FixtureEntry {
  const operation = 'listRunArtifacts';
  const all = LISTS[variant];
  if (!all) return refusal(operation, variant);
  const executionKey = queryParameter(request.urlWithParams, 'execution_key');
  const attemptNo = queryParameter(request.urlWithParams, 'attempt_no');
  const items = all.filter(
    (item) =>
      (executionKey === null || item.execution_key === executionKey) &&
      (attemptNo === null || item.attempt_no === Number(attemptNo)),
  );
  const first = queryParameter(request.urlWithParams, 'cursor') === null;
  const paged = variant === 'paged';
  return entry(operation, variant, 200, {
    items: paged ? (first ? items.slice(0, 2) : items.slice(2)) : items,
    next_cursor: paged && first && items.length > 2 ? 'older-files' : null,
  });
}

function address(artifactId: string, variant: string): FixtureEntry {
  const operation = 'getArtifactDownloadUrl';
  if (variant !== 'ok' && variant !== 'no-view') return refusal(operation, variant);
  return entry(operation, variant, 200, {
    artifact_id: artifactId,
    download_url: RUN_FILE_DOWNLOAD_URL,
    view_url: variant === 'no-view' ? null : RUN_FILE_VIEW_URL,
    expires_at: '2099-01-01T00:00:00Z',
  });
}

/** `undefined` leaves the request to the rest of the backend: another run, another file. */
export function findRunArtifactsFixture(
  request: HttpRequest<unknown>,
  path: string,
  variantFor: (operationId: string) => string,
): FixtureEntry | undefined {
  if (request.method !== 'GET') return undefined;
  if (path === `/runs/${runDetail.body.run_id}/artifacts`) {
    return fileList(request, variantFor('listRunArtifacts'));
  }
  const artifactId = /^\/artifacts\/([^/]+)\/download-url$/.exec(path)?.[1];
  if (artifactId && KNOWN_IDS.has(artifactId)) {
    return address(artifactId, variantFor('getArtifactDownloadUrl'));
  }
  return undefined;
}
