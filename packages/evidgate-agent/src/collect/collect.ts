// Collection of a job's reporter attachments: read the requests the test container left in the
// spool, admit only the files the artifact policy allows, and upload them one at a time through
// the CLI's uploader with the lease's own transport. A refusal is a skip with a code; a policy
// refusal counts as a violation. A stale lease, an aborted signal or the deadline stops the loop.
import { join, posix } from 'node:path';

import {
  attachmentRequestsDirectory,
  CliError,
  closeUploadFile,
  createAttachmentUploader,
  type AttachmentRequest,
  type AttachmentUploader,
  type UploadFile,
} from '@evidgate/cli/shared';

import type { ClaimedJob } from '../claim.js';
import type { Clock } from '../clock.js';
import type { LeaseGate } from '../delivery/gate.js';
import type { ArtifactOutcome, Collection, DeliveryServer } from '../delivery/types.js';
import type { JobPlan } from '../jobspec.js';
import type { Log } from '../log.js';
import { checkoutSegments, isAllowed, openCheckedFile, parseAllowPaths } from './checkoutPath.js';
import { checkKindPolicy, checkSizePolicy } from './policy.js';
import { codeOf, CollectRefusal } from './refusal.js';
import { readRequestSpool, type RequestEntry } from './requestSpool.js';

export interface CollectInput {
  /** Host directory the containers see as `/workspace`. */
  readonly workspaceDirectory: string;
  /** Host directory the containers see as `/spool`. */
  readonly spoolDirectory: string;
  readonly claim: ClaimedJob;
  readonly runId: string;
  readonly plan: JobPlan;
  readonly holdsSecrets: boolean;
  readonly server: DeliveryServer;
  readonly gate: LeaseGate;
  readonly clock: Clock;
  /** On `clock.elapsed()`: the moment collection stops. */
  readonly deadline: number;
  readonly log: Log;
}

interface PreparedFile {
  file: UploadFile | undefined;
}

interface Collector {
  readonly input: CollectInput;
  readonly allow: readonly (readonly string[])[];
  readonly uploader: AttachmentUploader;
  /** Every attachment of a job with a secret, or under a sensitive policy, is uploaded sensitive. */
  readonly sensitive: boolean;
  readonly prepared: PreparedFile;
  readonly artifacts: Map<string, ArtifactOutcome>;
  violations: number;
  sensitivityLogged: boolean;
}

const emptyEnv: Readonly<Record<string, string | undefined>> = Object.freeze({});

/** Reads the spool and uploads every admitted request; never throws for an untrusted request. */
export async function collectArtifacts(input: CollectInput): Promise<Collection> {
  const state = createCollector(input);
  const spool = await readRequestSpool(
    join(input.spoolDirectory, attachmentRequestsDirectory),
    { runId: input.runId, producerId: input.claim.producerId },
    input.log,
  );
  let stopped: string | undefined;
  let unprocessed = 0;
  for (const entry of spool.requests) {
    stopped ??= stopCode(input);
    if (stopped === undefined) {
      await collectOne(state, entry);
      continue;
    }
    if (!state.artifacts.has(entry.request.placeholderId)) {
      state.artifacts.set(entry.request.placeholderId, { skipped: stopped });
      unprocessed += 1;
    }
  }
  if (stopped !== undefined && unprocessed > 0) {
    input.log('attachment_collect_stopped', { code: stopped, count: unprocessed });
  }
  return { artifacts: state.artifacts, violations: state.violations };
}

function createCollector(input: CollectInput): Collector {
  const prepared: PreparedFile = { file: undefined };
  const uploader = createAttachmentUploader({
    env: emptyEnv,
    dirs: [],
    server: { apiUrl: input.server.apiUrl, bearer: input.server.bearer },
    open: (attachment) => {
      const file = prepared.file;
      if (file === undefined || file.path !== attachment.file) {
        return Promise.reject(
          new CliError('no checked attachment is open', { code: 'collect_internal' }),
        );
      }
      prepared.file = undefined;
      return Promise.resolve(file);
    },
    fetch: input.gate.fetch,
    sleep: (milliseconds) => input.gate.sleep(milliseconds),
    now: () => input.clock.elapsed(),
  });
  return {
    input,
    allow: parseAllowPaths(input.plan.artifactPolicy.allowPaths),
    uploader,
    sensitive: input.holdsSecrets || input.plan.artifactPolicy.defaultSensitivity === 'sensitive',
    prepared,
    artifacts: new Map(),
    violations: 0,
    sensitivityLogged: false,
  };
}

function stopCode(input: CollectInput): string | undefined {
  if (input.gate.stale) return 'stale_lease';
  if (input.gate.signal.aborted) return 'delivery_stopped';
  if (input.clock.elapsed() >= input.deadline) return 'collect_deadline';
  return undefined;
}

async function collectOne(state: Collector, entry: RequestEntry): Promise<void> {
  const { request, fileName } = entry;
  const name = posix.basename(request.file);
  const segments = admittedSegments(state, request, fileName, name);
  if (segments === undefined) return;
  const file = await openedFile(state, request, segments, name);
  if (file === undefined) return;
  const overSize = checkSizePolicy(file.size, request.kind, state.input.plan);
  if (overSize !== undefined) {
    await closeUploadFile(file);
    skipFile(state, request.placeholderId, overSize.code, name, overSize.violation);
    return;
  }
  await uploadOne(state, request, file, name);
}

/** The pure checks: duplicate placeholder, kind policy, and the checkout allow-list. */
function admittedSegments(
  state: Collector,
  request: AttachmentRequest,
  fileName: string,
  name: string,
): readonly string[] | undefined {
  const placeholderId = request.placeholderId;
  if (state.artifacts.has(placeholderId)) {
    state.input.log('attachment_request_skipped', {
      code: 'duplicate_placeholder',
      name: fileName,
    });
    return undefined;
  }
  const kindRefusal = checkKindPolicy(request.kind, state.input.plan, state.input.claim);
  if (kindRefusal !== undefined) {
    skipFile(state, placeholderId, kindRefusal.code, name, kindRefusal.violation);
    return undefined;
  }
  const segments = checkoutSegments(request.file);
  if (segments === undefined) {
    skipFile(state, placeholderId, 'path_refused', name, true);
    return undefined;
  }
  if (!isAllowed(segments, state.allow)) {
    skipFile(state, placeholderId, 'path_outside_allowlist', name, true);
    return undefined;
  }
  return segments;
}

async function openedFile(
  state: Collector,
  request: AttachmentRequest,
  segments: readonly string[],
  name: string,
): Promise<UploadFile | undefined> {
  try {
    return await openCheckedFile(state.input.workspaceDirectory, segments, request.file);
  } catch (error) {
    if (!(error instanceof CollectRefusal)) throw error;
    skipFile(state, request.placeholderId, error.code, name, error.violation);
    return undefined;
  }
}

async function uploadOne(
  state: Collector,
  request: AttachmentRequest,
  file: UploadFile,
  name: string,
): Promise<void> {
  const { input } = state;
  state.prepared.file = file;
  try {
    const result = await state.uploader.upload(
      {
        runId: input.runId,
        producerId: input.claim.producerId,
        executionKey: request.executionKey,
        attemptNo: request.attemptNo + input.claim.attemptOffset,
        kind: request.kind,
        mediaType: request.mediaType,
        file: request.file,
        ...(state.sensitive ? { sensitivity: 'sensitive' as const } : {}),
      },
      {
        deadlineMs: Math.max(0, input.deadline - input.clock.elapsed()),
        signal: input.gate.signal,
      },
    );
    state.artifacts.set(request.placeholderId, { artifactId: result.artifactId });
  } catch (error) {
    await closePrepared(state);
    skipUpload(state, request.placeholderId, codeOf(error, 'collect_failed'), name);
  }
}

async function closePrepared(state: Collector): Promise<void> {
  const file = state.prepared.file;
  state.prepared.file = undefined;
  if (file !== undefined) {
    await closeUploadFile(file);
  }
}

function skipFile(
  state: Collector,
  placeholderId: string,
  code: string,
  name: string,
  violation: boolean,
): void {
  state.artifacts.set(placeholderId, { skipped: code });
  if (violation) state.violations += 1;
  state.input.log('attachment_skipped', { code, name });
}

// An unconfirmed sensitivity is one log per job: the same server answer is not repeated per file.
function skipUpload(state: Collector, placeholderId: string, code: string, name: string): void {
  state.artifacts.set(placeholderId, { skipped: code });
  if (code === 'sensitivity_unconfirmed') {
    if (!state.sensitivityLogged) {
      state.sensitivityLogged = true;
      state.input.log('attachment_sensitivity_unconfirmed', { code });
    }
    return;
  }
  state.input.log('attachment_skipped', { code, name });
}
