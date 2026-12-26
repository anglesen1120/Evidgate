// Stores what a run captured under the script it registered: per file `upload-url` → presigned
// PUT → `complete`, with one time bound per file and one for all of them. A failure is only
// counted under a closed reason: the script is already registered and stays so, and neither
// page text, a URL nor a server message leaves this module.
import { createHash, randomUUID } from 'node:crypto';

import {
  completeGeneratedScriptArtifact,
  createGeneratedScriptArtifactUploadUrl,
  type Client,
} from '@evidgate/sdk';

import { CliError } from '../errors.js';
import { isRetryable, retryAfter } from '../sender.js';
import { serverErrorFromResponse, transportError } from '../serverError.js';
import { describeUploadError } from '../uploadErrors.js';
import { deriveCompleteIdempotencyKey } from '../uploadKeys.js';
import { putBytesWithRetry } from '../uploadPut.js';
import { readComplete, readUploadUrl } from '../uploadResponse.js';
import { retryAttempts, type Attempt, type UploadRetryDeps } from '../uploadRetry.js';
import type { CaptureOutcome, CapturedFile } from './captureTypes.js';

export type EvidenceReason =
  | 'capture_unavailable'
  | 'kind_disabled'
  | 'payload_too_large'
  | 'quota_exceeded'
  | 'file_limit'
  | 'upload_refused'
  | 'upload_timeout';

export interface EvidenceSummary {
  /** Files the server holds, including ones it already held. */
  readonly stored: number;
  /** Not captured, or not kept by a limit or a policy. */
  readonly skipped: number;
  /** The upload did not go through. */
  readonly failed: number;
  readonly reasons: Readonly<Partial<Record<EvidenceReason, number>>>;
}

export const fileDeadlineMs = 30_000;
export const evidenceDeadlineMs = 120_000;

/** The reasons that count as `failed`; every other one is `skipped`. */
const failureReasons: Readonly<Partial<Record<EvidenceReason, true>>> = {
  upload_refused: true,
  upload_timeout: true,
};

/** The server codes with a reason of their own; every other one is `upload_refused`. */
const serverReasons: Readonly<Record<string, EvidenceReason>> = {
  kind_disabled: 'kind_disabled',
  payload_too_large: 'payload_too_large',
  quota_exceeded: 'quota_exceeded',
  script_file_limit: 'file_limit',
};

const mediaTypes = { a11y_snapshot: 'application/json', screenshot: 'image/png' } as const;

export interface EvidenceTarget {
  readonly client: Client;
  readonly projectId: string;
  readonly scriptId: string;
  readonly deps: UploadRetryDeps & { readonly fetch: typeof fetch };
}

/** Ends one file's attempts; `stored` for a file the server already holds. */
class Outcome extends Error {
  constructor(readonly reason: EvidenceReason | 'stored') {
    super(reason);
  }
}

function refused(
  result: { readonly error?: unknown },
  response: Response,
  now: number,
): Attempt<never> {
  const { code } = serverErrorFromResponse(result.error, response, {
    code: 'request_failed',
    message: 'the evidence upload was refused',
  });
  const reason =
    code === 'artifact_already_stored'
      ? 'stored'
      : Object.hasOwn(serverReasons, code)
        ? (serverReasons[code] as EvidenceReason)
        : 'upload_refused';
  const wait = retryAfter(response, now);
  return {
    ok: false,
    error: new Outcome(reason),
    // A spent quota does not come back within this run.
    retryable: reason !== 'quota_exceeded' && isRetryable(response.status, result.error),
    ...(wait === undefined ? {} : { retryAfterMs: wait }),
  };
}

/** One of the two JSON calls, under the shared retry policy. */
async function call<T>(
  target: EvidenceTarget,
  deadlineAt: number,
  send: (signal: AbortSignal) => Promise<{
    readonly data?: unknown;
    readonly error?: unknown;
    readonly response?: Response;
  }>,
  read: (data: unknown) => T,
): Promise<T> {
  return retryAttempts(
    async (_attemptNo, signal): Promise<Attempt<T>> => {
      const result = await send(signal);
      if (result.response === undefined) {
        return { ok: false, error: transportError(result.error), retryable: true };
      }
      if (!result.response.ok) return refused(result, result.response, target.deps.now());
      return { ok: true, value: read(result.data) };
    },
    { deadlineAt, deps: target.deps, describe: describeUploadError },
  );
}

async function sendFile(
  target: EvidenceTarget,
  file: CapturedFile,
  deadlineAt: number,
): Promise<void> {
  const { client, deps } = target;
  const sha256 = `sha256:${createHash('sha256').update(file.bytes).digest('hex')}`;
  const path = { p: target.projectId, s: target.scriptId };
  // One key per file of this run: a retry replays the mint. A later run is answered by the
  // server's own duplicate check instead of a stored, expired URL.
  const key = randomUUID();
  const presigned = await call(
    target,
    deadlineAt,
    (signal) =>
      createGeneratedScriptArtifactUploadUrl({
        client,
        path,
        headers: { 'Idempotency-Key': key },
        body: {
          kind: file.kind,
          media_type: mediaTypes[file.kind],
          bytes: file.bytes.length,
          sha256,
          step_nos: [...file.stepNos],
        },
        signal,
      }),
    readUploadUrl,
  );
  await putBytesWithRetry({ presigned, bytes: file.bytes, sha256, deadlineAt, deps });
  const artifactId = presigned.artifact_id;
  const completed = await call(
    target,
    deadlineAt,
    (signal) =>
      completeGeneratedScriptArtifact({
        client,
        path: { ...path, a: artifactId },
        headers: {
          'Idempotency-Key': deriveCompleteIdempotencyKey({
            artifactId,
            fileSha256: sha256,
            size: file.bytes.length,
          }),
        },
        signal,
      }),
    (data) => readComplete(data, artifactId),
  );
  if (completed.state !== 'ready') {
    throw new Outcome(
      completed.failure_code === 'too_large' ? 'payload_too_large' : 'upload_refused',
    );
  }
}

/** Why the file is not stored, or `undefined` when the server holds it. */
async function storeFile(
  target: EvidenceTarget,
  file: CapturedFile,
  deadlineAt: number,
): Promise<EvidenceReason | undefined> {
  try {
    await sendFile(target, file, deadlineAt);
    return undefined;
  } catch (error) {
    if (error instanceof Outcome) return error.reason === 'stored' ? undefined : error.reason;
    const timedOut =
      target.deps.now() >= deadlineAt ||
      (error instanceof CliError && error.code === 'deadline_exceeded');
    return timedOut ? 'upload_timeout' : 'upload_refused';
  }
}

/** Never throws; at most `maxFiles` files are sent, one after the other. */
export async function uploadEvidence(
  target: EvidenceTarget,
  captured: CaptureOutcome,
  maxFiles: number,
): Promise<EvidenceSummary> {
  const reasons: Partial<Record<EvidenceReason, number>> = {};
  let stored = 0;
  let skipped = 0;
  let failed = 0;
  const count = (reason: EvidenceReason, files = 1): void => {
    if (files === 0) return;
    reasons[reason] = (reasons[reason] ?? 0) + files;
    if (failureReasons[reason] === true) failed += files;
    else skipped += files;
  };
  count('capture_unavailable', captured.unavailable);
  count('file_limit', captured.overLimit + Math.max(0, captured.files.length - maxFiles));
  const endsAt = target.deps.now() + evidenceDeadlineMs;
  for (const file of captured.files.slice(0, maxFiles)) {
    const now = target.deps.now();
    const reason =
      now >= endsAt
        ? 'upload_timeout'
        : await storeFile(target, file, Math.min(endsAt, now + fileDeadlineMs));
    if (reason === undefined) stored += 1;
    else count(reason);
  }
  return { stored, skipped, failed, reasons };
}
