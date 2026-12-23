// The parent half of delegated uploads. Everything arriving here comes from a process that
// runs the developer's test code, so it is untrusted: one closed message shape, a bounded
// number of them, and the same path, size and kind guard `artifacts upload` applies.
import { CliError } from '../errors.js';
import { delegatedReply, readDelegatedRequest } from '../uploadDelegation.js';

import type { AttachmentUploader } from '../attachmentUpload.js';
import type { DelegatedReply, DelegatedRequest } from '../uploadDelegation.js';

export const maxDelegatedUploads = 2000;
const maxConcurrentUploads = 4;

export interface UploadBrokerOptions {
  readonly uploader: AttachmentUploader;
  readonly runId: string;
  /** The one producer slot this command writes; a request naming another is refused. */
  readonly producerId: string;
  /** Kinds the run's capture configuration switched off. */
  readonly disabledKinds: ReadonlySet<string>;
}

export interface UploadBroker {
  /** Takes one raw IPC message; `reply` is called at most once, and only for a request. */
  readonly handle: (message: unknown, reply: (answer: Record<string, unknown>) => void) => void;
  /** The child is gone: drop what has not started, abort the rest, and wait for it. */
  readonly close: (abandoned: boolean) => Promise<void>;
}

export function createUploadBroker(options: UploadBrokerOptions): UploadBroker {
  const controller = new AbortController();
  const active = new Set<Promise<void>>();
  const queued: Array<() => void> = [];
  let accepted = 0;

  const answer = async (request: DelegatedRequest): Promise<DelegatedReply> => {
    const { id, producerId, kind } = request;
    if (producerId !== options.producerId) return { id, ok: false, code: 'upload_refused' };
    if (options.disabledKinds.has(kind)) return { id, ok: false, code: 'capture_disabled' };
    try {
      const uploaded = await options.uploader.upload(
        { ...request, runId: options.runId },
        { deadlineMs: request.deadlineMs, signal: controller.signal },
      );
      return { id, ok: true, artifactId: uploaded.artifactId, bytes: uploaded.bytes };
    } catch (error) {
      // Only the closed code crosses back: a message or hint may quote server text.
      return { id, ok: false, code: error instanceof CliError ? error.code : 'upload_failed' };
    }
  };

  const start = (request: DelegatedRequest, reply: (m: Record<string, unknown>) => void): void => {
    const task: Promise<void> = answer(request).then((result) => {
      active.delete(task);
      queued.shift()?.();
      reply(delegatedReply(result));
    });
    active.add(task);
  };

  return {
    handle: (message, reply) => {
      const request = readDelegatedRequest(message);
      if (request === undefined) return;
      if (accepted >= maxDelegatedUploads) {
        reply(delegatedReply({ id: request.id, ok: false, code: 'attachment_limit' }));
        return;
      }
      accepted += 1;
      if (active.size < maxConcurrentUploads) start(request, reply);
      else queued.push(() => start(request, reply));
    },
    close: async (abandoned) => {
      if (abandoned) {
        queued.length = 0;
        controller.abort();
      }
      // A finishing upload starts the next queued one, so wait until nothing is left.
      while (active.size > 0) await Promise.all(active);
    },
  };
}
