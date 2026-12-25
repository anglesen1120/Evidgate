// Attachment upload left to the program that runs a job, for a test process that holds no
// credential. The reporter writes one request per attachment into the spool and gets a placeholder
// id; the runner uploads after the tests and puts the real artifact id where the placeholder was.
import { randomUUID } from 'node:crypto';
import { mkdir, stat, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from './errors.js';
import { attachmentFields, type AttachmentFields } from './uploadDelegation.js';
import { artifactKinds, type ArtifactKind } from './uploadPaths.js';

import type {
  AttachmentUploader,
  AttachmentUploadInput,
  AttachmentUploadContext,
  AttachmentUploadResult,
} from './attachmentUpload.js';

export const attachmentRequestsDirectory = 'attachment-requests';
/** A request holds ids, a kind, a media type and one path; anything larger is not one. */
export const maxAttachmentRequestBytes = 16 * 1024;

const protocol = 'evidgate.attachment-request.v1';
const requestKeys = [
  'protocol',
  'placeholderId',
  'runId',
  'producerId',
  'executionKey',
  'attemptNo',
  'kind',
  'mediaType',
  'file',
];
const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export interface AttachmentRequest extends AttachmentFields {
  /** The id the reporter put into its events in place of an artifact id. */
  readonly placeholderId: string;
  readonly runId: string;
}

// The size and the kind are checked by the program that uploads, against its own policy.
const unknownCaps: Readonly<Record<ArtifactKind, number | undefined>> = Object.freeze(
  Object.fromEntries(artifactKinds.map((kind) => [kind, undefined])),
) as Readonly<Record<ArtifactKind, number | undefined>>;

export function createSpoolRequestUploader(spoolDir: string): AttachmentUploader {
  const directory = join(spoolDir, attachmentRequestsDirectory);
  const upload = async (
    input: AttachmentUploadInput,
    ctx?: AttachmentUploadContext,
  ): Promise<AttachmentUploadResult> => {
    if (ctx?.signal?.aborted === true) {
      throw new CliError('the attachment was not queued', { code: 'upload_aborted' });
    }
    const { size } = await stat(input.file);
    const { runId, producerId, executionKey, attemptNo, kind, mediaType, file } = input;
    const placeholderId = randomUUID();
    await mkdir(directory, { recursive: true, mode: 0o700 });
    await writeFile(
      join(directory, `${placeholderId}.json`),
      JSON.stringify({
        protocol,
        placeholderId,
        runId,
        producerId,
        executionKey,
        attemptNo,
        kind,
        mediaType,
        file,
      }),
      { flag: 'wx', mode: 0o600 },
    );
    return { artifactId: placeholderId, bytes: size };
  };
  return Object.freeze({ upload, kindMaxBytes: unknownCaps });
}

/** `undefined` for anything that is not exactly one well-formed request. */
export function readAttachmentRequest(text: string): AttachmentRequest | undefined {
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return undefined;
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return undefined;
  const record: Record<string, unknown> = { ...value };
  if (record['protocol'] !== protocol) return undefined;
  if (Object.keys(record).some((key) => !requestKeys.includes(key))) return undefined;
  const fields = attachmentFields(record);
  const { placeholderId, runId } = record;
  if (fields === undefined || typeof runId !== 'string') return undefined;
  if (typeof placeholderId !== 'string' || !uuidPattern.test(placeholderId)) return undefined;
  return { ...fields, placeholderId, runId };
}
