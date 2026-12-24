// Upload-url, complete and download-url of the manual-run fixture scenario. File names ending in
// a known trigger select a refusal or a transfer outcome (`too-large.png`, `scan-pending.png`,
// `delayed.png`, ...) so one run can exercise every file state without its own toggle.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { commonRefusal, refuse, reply } from './fixture-manual-run-answers';
import { invalidField, withVariantLatency } from './fixture-manual-run-checks';
import { keyedWrite } from './fixture-manual-run-keyed';
import {
  closeRunState,
  type ArtifactRecord,
  type ManualRunState,
  type StoredAnswer,
} from './fixture-manual-run-state';
import { syntheticId, type RunCase, type RunRecord } from './fixture-manual-run-seed';
import { objectBody } from './fixture-requirements';

const STORAGE_HOST = '/fixture-storage';
const DOWNLOAD_HOST = 'https://fixture-download.invalid';

const NAME_REFUSALS: readonly {
  readonly suffix: string;
  readonly status: number;
  readonly code: string;
}[] = [
  { suffix: 'too-large.png', status: 413, code: 'payload_too_large' },
  { suffix: 'quota.png', status: 429, code: 'quota_exceeded' },
  { suffix: 'kind-off.png', status: 422, code: 'kind_disabled' },
  { suffix: 'size-range.png', status: 422, code: 'size_out_of_range' },
  { suffix: 'checksum.png', status: 422, code: 'checksum_invalid' },
];

function fileNameOf(body: Readonly<Record<string, unknown>>): string {
  const raw = body['file_name'];
  return typeof raw === 'string' ? raw : '';
}

function mediaAllowed(kind: unknown, mediaType: string): boolean {
  if (kind === 'screenshot') return mediaType.startsWith('image/');
  if (kind === 'video') return mediaType.startsWith('video/');
  if (kind === 'trace') {
    return ['application/zip', 'application/x-zip-compressed', 'application/x-zip'].includes(
      mediaType,
    );
  }
  return false;
}

function pathSuffixFor(name: string): string {
  if (name.endsWith('slow.png') || name.endsWith('slow.mp4') || name.endsWith('slow.zip'))
    return 'slow';
  if (name.endsWith('delayed.png')) return 'delayed';
  if (name.endsWith('flaky.png')) return 'flaky';
  if (name.endsWith('upload-failed.png')) return 'refused';
  return 'file';
}

function artifactFor(
  state: ManualRunState,
  runId: string,
  runCase: RunCase,
  body: Readonly<Record<string, unknown>>,
  expiresAt: string,
): { readonly artifact: ArtifactRecord; readonly answer: StoredAnswer } {
  state.counter += 1;
  const artifactId = syntheticId(
    '018f0000-0000-7000-8a00',
    `${runId}:${runCase.runCaseId}:${state.counter}`,
    state.counter,
  );
  const kind = body['kind'] as ArtifactRecord['kind'];
  const name = fileNameOf(body);
  const artifact: ArtifactRecord = {
    artifactId,
    runId,
    runCaseId: runCase.runCaseId,
    kind,
    mediaType:
      typeof body['media_type'] === 'string' ? body['media_type'] : 'application/octet-stream',
    bytes: typeof body['bytes'] === 'number' ? body['bytes'] : 0,
    sha256: typeof body['sha256'] === 'string' ? body['sha256'] : '',
    fileName: name === '' ? null : name,
    state: 'pending',
    scanState: null,
    failureCode: null,
    usedByResultId: null,
  };
  state.artifacts.set(artifactId, artifact);
  const answer: StoredAnswer = {
    status: 200,
    body: {
      artifact_id: artifactId,
      object_key: `manual-run/${runId}/${artifactId}`,
      upload_url: `${location.origin}${STORAGE_HOST}/objects/${artifactId}/${pathSuffixFor(name)}`,
      required_headers: { 'Content-Type': artifact.mediaType },
      expires_at: expiresAt,
    },
  };
  return { artifact, answer };
}

function uploadBodyRefusal(
  request: HttpRequest<unknown>,
  operation: string,
  body: Readonly<Record<string, unknown>>,
  name: string,
): FixtureEntry | undefined {
  if (name.endsWith('media-type.png')) {
    return invalidField(request, operation, '/media_type', 'media_type_not_allowed');
  }
  const named = NAME_REFUSALS.find((row) => name.endsWith(row.suffix));
  if (named !== undefined) {
    return refuse(
      request,
      operation,
      named.status,
      named.code,
      [{ path: '/file_name', reason: named.code }],
      { retryable: named.status === 429 },
    );
  }
  const kind = body['kind'];
  const mediaType = typeof body['media_type'] === 'string' ? body['media_type'].toLowerCase() : '';
  if (kind !== 'screenshot' && kind !== 'video' && kind !== 'trace') {
    return refuse(request, operation, 422, 'kind_unknown');
  }
  if (!mediaAllowed(kind, mediaType)) {
    return invalidField(request, operation, '/media_type', 'media_type_not_allowed');
  }
  const bytes = body['bytes'];
  if (typeof bytes !== 'number' || !Number.isSafeInteger(bytes) || bytes <= 0) {
    return invalidField(request, operation, '/bytes', 'size_out_of_range');
  }
  const sha = body['sha256'];
  if (typeof sha !== 'string' || !/^sha256:[0-9a-f]{64}$/.test(sha)) {
    return invalidField(request, operation, '/sha256', 'checksum_invalid');
  }
  return undefined;
}

export function handleUploadUrl(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  runCaseId: string,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'closed-by-other') {
    closeRunState(state, run);
    return refuse(request, operation, 409, 'manual_run_closed');
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  if (run.state === 'closed') return refuse(request, operation, 409, 'manual_run_closed');
  const runCase = run.cases.find((row) => row.runCaseId === runCaseId);
  if (runCase === undefined) return refuse(request, operation, 404, 'not_found');
  const body = objectBody(request);
  const name = fileNameOf(body);
  const refused = uploadBodyRefusal(request, operation, body, name);
  if (refused !== undefined) return refused;
  const expiresAt = name.endsWith('expired.png')
    ? new Date(Date.now() - 60_000).toISOString()
    : new Date(Date.now() + 15 * 60_000).toISOString();
  const entry = keyedWrite(
    state,
    request,
    { operation, scope: `upload-url:${runCaseId}`, variant, lostOnce: variant === 'lost-once' },
    () => artifactFor(state, run.runId, runCase, body, expiresAt).answer,
  );
  return withVariantLatency(entry, variant);
}

/** Finish the upload: a rejected file keeps no scan state; a ready one carries its scan outcome. */
function completeArtifact(artifact: ArtifactRecord, variant: string): StoredAnswer {
  const name = artifact.fileName ?? '';
  if (variant === 'rejected' || name.endsWith('rejected.png')) {
    artifact.state = 'rejected';
    artifact.scanState = null;
    artifact.failureCode = 'checksum_mismatch';
    return {
      status: 200,
      body: {
        artifact_id: artifact.artifactId,
        state: 'rejected',
        bytes: null,
        scan_state: null,
        failure_code: artifact.failureCode,
      },
    };
  }
  artifact.state = 'ready';
  if (variant === 'scan-pending' || name.endsWith('scan-pending.png')) {
    artifact.scanState = 'pending';
  } else if (variant === 'scan-flagged' || name.endsWith('scan-flagged.png')) {
    artifact.scanState = 'flagged';
  } else {
    artifact.scanState = 'clean';
  }
  artifact.failureCode = null;
  return {
    status: 200,
    body: {
      artifact_id: artifact.artifactId,
      state: 'ready',
      bytes: artifact.bytes,
      scan_state: artifact.scanState,
      failure_code: null,
    },
  };
}

export function handleComplete(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  runCaseId: string,
  artifactId: string,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'closed-by-other') {
    closeRunState(state, run);
    return refuse(request, operation, 409, 'manual_run_closed');
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  if (run.state === 'closed') return refuse(request, operation, 409, 'manual_run_closed');
  const artifact = state.artifacts.get(artifactId);
  if (artifact === undefined || artifact.runId !== run.runId || artifact.runCaseId !== runCaseId) {
    return refuse(request, operation, 404, 'not_found');
  }
  const entry = keyedWrite(
    state,
    request,
    {
      operation,
      scope: `complete:${artifactId}`,
      variant,
      lostOnce: variant === 'lost-once' || variant === 'failed-once',
    },
    () => completeArtifact(artifact, variant),
  );
  return withVariantLatency(entry, variant);
}

export function handleDownload(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  artifactId: string,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'sensitivity-forbidden') {
    return refuse(request, operation, 403, 'sensitivity_forbidden');
  }
  if (variant === 'state-conflict') {
    return refuse(request, operation, 409, 'artifact_state_conflict');
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  const artifact = state.artifacts.get(artifactId);
  if (artifact === undefined) return refuse(request, operation, 404, 'not_found');
  if (artifact.state !== 'ready' || artifact.scanState !== 'clean') {
    return refuse(request, operation, 409, 'artifact_state_conflict');
  }
  return reply(request, operation, {
    artifact_id: artifactId,
    download_url: `${DOWNLOAD_HOST}/files/${artifactId}?sig=fixture-signature`,
    expires_at: new Date(Date.now() + 5 * 60_000).toISOString(),
  });
}
