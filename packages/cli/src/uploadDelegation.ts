// Attachment upload on behalf of a process that holds no credential. `evidgate run` spawns
// Playwright without any token, so the reporter's uploader asks its parent over Node's IPC
// channel and gets back an artifact id or a code: never a token, never a presigned URL.
import { deferred } from './deferred.js';
import { CliError } from './errors.js';
import { artifactKindMaxBytes, artifactKinds, type ArtifactKind } from './uploadPaths.js';

import type {
  AttachmentUploadContext,
  AttachmentUploader,
  AttachmentUploadInput,
  AttachmentUploadResult,
} from './attachmentUpload.js';

/** Set to `ipc` only by `evidgate run`; a CI job never delegates, IPC channel or not. */
export const delegationEnvName = 'EVIDGATE_ATTACHMENT_DELEGATE';
export const delegationEnvValue = 'ipc';
/** A runner that reads attachment requests from the spool after the tests sets this value. */
export const spoolDelegationValue = 'spool';

const protocol = 'evidgate.upload.v1';
const maxFileChars = 4096;
const maxAttemptNo = 10_000;
const maxDeadlineMs = 86_400_000;
const executionKeyPattern = /^[0-9a-f]{64}$/;
const mediaTypePattern = /^[\x20-\x7e]{1,127}$/;
const artifactIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const codePattern = /^[a-z0-9_.-]{1,64}$/;

/** The members of a request that name one attachment. */
export interface AttachmentFields {
  readonly producerId: string;
  readonly executionKey: string;
  readonly attemptNo: number;
  readonly kind: ArtifactKind;
  readonly mediaType: string;
  readonly file: string;
}

/** What the child may ask for. The run is the parent's own and is never taken from here. */
export interface DelegatedRequest extends AttachmentFields {
  readonly id: number;
  readonly deadlineMs: number;
}

export type DelegatedReply =
  | { readonly id: number; readonly ok: true; readonly artifactId: string; readonly bytes: number }
  | { readonly id: number; readonly ok: false; readonly code: string };

const requestKeys = [
  'protocol',
  'id',
  'producerId',
  'executionKey',
  'attemptNo',
  'kind',
  'mediaType',
  'file',
  'deadlineMs',
];

function fields(message: unknown): Record<string, unknown> | undefined {
  if (typeof message !== 'object' || message === null || Array.isArray(message)) return undefined;
  const record: Record<string, unknown> = { ...message };
  return record['protocol'] === protocol ? record : undefined;
}

function isCount(value: unknown, max: number): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 1 && value <= max;
}

function isText(value: unknown, pattern: RegExp): value is string {
  return typeof value === 'string' && pattern.test(value);
}

function isKind(value: unknown): value is ArtifactKind {
  return typeof value === 'string' && artifactKinds.some((kind) => kind === value);
}

/** The attachment a request names, or `undefined` when any member is not well formed. */
export function attachmentFields(record: Record<string, unknown>): AttachmentFields | undefined {
  const { producerId, executionKey, attemptNo, kind, mediaType, file } = record;
  if (!isCount(attemptNo, maxAttemptNo) || !isKind(kind)) return undefined;
  if (!isText(executionKey, executionKeyPattern) || !isText(mediaType, mediaTypePattern)) {
    return undefined;
  }
  if (typeof producerId !== 'string' || typeof file !== 'string') return undefined;
  if (file.length === 0 || file.length > maxFileChars || file.includes('\0')) return undefined;
  return { producerId, executionKey, attemptNo, kind, mediaType, file };
}

/** `undefined` for anything that is not exactly one well-formed request. */
export function readDelegatedRequest(message: unknown): DelegatedRequest | undefined {
  const record = fields(message);
  if (record === undefined) return undefined;
  if (Object.keys(record).some((key) => !requestKeys.includes(key))) return undefined;
  const { id, deadlineMs } = record;
  if (!isCount(id, Number.MAX_SAFE_INTEGER) || !isCount(deadlineMs, maxDeadlineMs)) {
    return undefined;
  }
  const attachment = attachmentFields(record);
  return attachment === undefined ? undefined : { id, ...attachment, deadlineMs };
}

/** The reply as it goes on the wire. */
export function delegatedReply(reply: DelegatedReply): Record<string, unknown> {
  return { protocol, ...reply };
}

function readReply(message: unknown): DelegatedReply | undefined {
  const record = fields(message);
  if (record === undefined) return undefined;
  const { id, ok, artifactId, code } = record;
  const bytes = record['bytes'];
  if (!isCount(id, Number.MAX_SAFE_INTEGER)) return undefined;
  if (ok === false && isText(code, codePattern)) return { id, ok, code };
  if (ok !== true || !isText(artifactId, artifactIdPattern)) return undefined;
  if (typeof bytes !== 'number' || !Number.isSafeInteger(bytes) || bytes < 0) return undefined;
  return { id, ok, artifactId, bytes };
}

/** The half of an IPC channel the child side uses; `process` is adapted to it. */
export interface DelegationChannel {
  readonly connected: () => boolean;
  readonly send: (message: Record<string, unknown>, failed: () => void) => void;
  /** Listens until the returned function is called; a listener is what keeps the channel open. */
  readonly listen: (onMessage: (message: unknown) => void, onClose: () => void) => () => void;
}

/** This process's IPC channel to its parent, when it has one. */
export function processChannel(): DelegationChannel | undefined {
  const send = process.send?.bind(process);
  if (send === undefined) return undefined;
  return {
    connected: () => process.connected,
    send: (message, failed) => {
      send(message, undefined, undefined, (error) => {
        if (error !== null) failed();
      });
    },
    listen: (onMessage, onClose) => {
      process.on('message', onMessage);
      process.on('disconnect', onClose);
      return () => {
        process.off('message', onMessage);
        process.off('disconnect', onClose);
      };
    },
  };
}

interface Pending {
  readonly resolve: (result: AttachmentUploadResult) => void;
  readonly reject: (error: CliError) => void;
}

function refusal(code: string): CliError {
  return new CliError(`the attachment was not uploaded (${code})`, { code });
}

/**
 * The uploader the reporter gets when its parent holds the credential. Every upload settles:
 * on the reply, on its deadline, on the caller's abort, or when the channel closes.
 */
export function createDelegatedUploader(
  channel: DelegationChannel,
  defaultDeadlineMs: number,
): AttachmentUploader {
  const pending = new Map<number, Pending>();
  let nextId = 0;
  let detach: (() => void) | undefined;

  const take = (id: number): Pending | undefined => {
    const entry = pending.get(id);
    pending.delete(id);
    if (pending.size === 0) {
      detach?.();
      detach = undefined;
    }
    return entry;
  };
  const onMessage = (message: unknown): void => {
    const reply = readReply(message);
    if (reply === undefined) return;
    const entry = take(reply.id);
    if (entry === undefined) return;
    if (reply.ok) entry.resolve({ artifactId: reply.artifactId, bytes: reply.bytes });
    else entry.reject(refusal(reply.code));
  };
  const onClose = (): void => {
    for (const id of [...pending.keys()]) take(id)?.reject(refusal('upload_aborted'));
  };

  const upload = async (
    input: AttachmentUploadInput,
    ctx?: AttachmentUploadContext,
  ): Promise<AttachmentUploadResult> => {
    const signal = ctx?.signal;
    if (signal?.aborted === true || !channel.connected()) throw refusal('upload_aborted');
    const deadlineMs = Math.max(1, Math.floor(ctx?.deadlineMs ?? defaultDeadlineMs));
    nextId += 1;
    const id = nextId;
    const abandon = (): void => take(id)?.reject(refusal('upload_aborted'));
    const settled = deferred<AttachmentUploadResult>();
    pending.set(id, settled);
    detach ??= channel.listen(onMessage, onClose);
    // Above this a Node timer would fire at once.
    const bounded = Math.min(deadlineMs, maxDeadlineMs);
    const timer = setTimeout(abandon, bounded);
    signal?.addEventListener('abort', abandon, { once: true });
    const { producerId, executionKey, attemptNo, kind, mediaType, file } = input;
    const request = { protocol, id, producerId, executionKey, attemptNo, kind, mediaType, file };
    try {
      channel.send({ ...request, deadlineMs: bounded }, abandon);
      return await settled.promise;
    } finally {
      clearTimeout(timer);
      signal?.removeEventListener('abort', abandon);
    }
  };

  return Object.freeze({ upload, kindMaxBytes: artifactKindMaxBytes });
}
