// Evidence files of one run case, staged in memory until the next result is recorded. Transport
// is checksum -> upload URL -> presigned PUT -> complete; the signed URL stays inside the job.
// At most 10 files per result: an 11th is refused before any request and the first 10 stay.
import { DOCUMENT } from '@angular/common';
import { inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { sha256Of } from '../generation/generation-attachment-models';
import {
  createFilesIo,
  deliver,
  downloadProblemOf,
  EMPTY_FILES,
  isExpired,
  itemChange,
  problemOf,
  refusalOf,
  type FilesState,
  type ItemChanges,
  type ManualRunFilesHandlers,
  type UploadJob,
} from './manual-run-files.model';
import {
  FILE_BLOCKING,
  FILE_MAX,
  fileKindFor,
  isAccessLost,
  isReadyFile,
  isRunClosed,
  mediaTypeOf,
  type FileItem,
  type FileProblem,
} from './manual-run.model';

export type {
  DownloadProblem,
  FileLimitNotice,
  ManualRunFilesHandlers,
} from './manual-run-files.model';

export const ManualRunFilesStore = signalStore(
  withState<FilesState>(EMPTY_FILES),
  withProps(() => ({
    data: inject(ManualRunsDataService),
    document: inject(DOCUMENT),
    io: createFilesIo(),
  })),
  withMethods((store) => {
    function items(runCaseId: string): readonly FileItem[] {
      return store.byCase()[runCaseId] ?? [];
    }

    function updateItem(runCaseId: string, localId: string, changes: ItemChanges): FileItem | null {
      const next = itemChange(items(runCaseId), localId, changes);
      if (next === null) return null;
      patchState(store, { byCase: { ...store.byCase(), [runCaseId]: next } });
      return next.find((item) => item.localId === localId) ?? null;
    }

    function failedItem(runCaseId: string, localId: string): FileItem | null {
      return items(runCaseId).find((item) => item.localId === localId) ?? null;
    }

    function settleWith(job: UploadJob, item: FileItem | null): void {
      if (item !== null) store.io.handlers?.onSettled(item);
    }

    function toExpired(job: UploadJob): void {
      job.resume = 'send';
      const item = updateItem(job.runCaseId, job.localId, {
        phase: 'expired',
        progress: null,
        problem: problemOf('expired'),
      });
      settleWith(job, item);
    }

    function toFailed(job: UploadJob, problem: FileProblem): void {
      const item = updateItem(job.runCaseId, job.localId, {
        phase: 'failed',
        progress: null,
        problem,
      });
      settleWith(job, item);
    }

    function handleFailure(job: UploadJob, error: ApiError): void {
      if (isRunClosed(error)) {
        job.uploadIntent.settle(null);
        job.completeIntent.settle(null);
        updateItem(job.runCaseId, job.localId, {
          phase: 'unavailable',
          progress: null,
          problem: problemOf('unavailable', error.code),
        });
        store.io.handlers?.onClosed();
        return;
      }
      if (isAccessLost(error)) {
        updateItem(job.runCaseId, job.localId, { phase: 'failed', progress: null });
        store.io.handlers?.onAccessLost(error);
        return;
      }
      const refusal = refusalOf(error);
      if (refusal !== null) {
        job.uploadIntent.settle(null);
        job.completeIntent.settle(null);
        const item = updateItem(job.runCaseId, job.localId, {
          phase: 'refused',
          progress: null,
          problem: refusal,
        });
        settleWith(job, item);
        return;
      }
      if (error.kind === 'rate_limited') {
        toFailed(job, problemOf('rate_limited', error.code, error.retryAfterSeconds));
        return;
      }
      toFailed(job, problemOf('failed', error.code, error.retryAfterSeconds));
    }

    async function prepareUpload(
      runId: string,
      job: UploadJob,
      signal: AbortSignal,
    ): Promise<void> {
      updateItem(job.runCaseId, job.localId, { phase: 'selecting', progress: null });
      const sha256 = await sha256Of(job.file);
      if (signal.aborted) return;
      const body = {
        kind: job.kind,
        media_type: job.mediaType,
        bytes: job.file.size,
        sha256,
        file_name: job.file.name,
      };
      const key = job.uploadIntent.keyFor(body);
      const upload = await store.data.requestUpload(runId, job.runCaseId, body, key, signal);
      if (signal.aborted) return;
      job.uploadIntent.settle(null);
      job.artifactId = upload.artifact_id;
      job.url = upload.upload_url;
      job.headers = upload.required_headers;
      const expires = Date.parse(upload.expires_at);
      job.expiresAt = Number.isFinite(expires) ? expires : null;
      const origin = store.document.defaultView?.location.origin ?? '';
      try {
        job.sameOrigin = new URL(upload.upload_url, origin || undefined).origin === origin;
      } catch {
        job.sameOrigin = false;
      }
      job.resume = 'send';
    }

    async function transfer(job: UploadJob, signal: AbortSignal): Promise<boolean> {
      if (isExpired(job)) {
        toExpired(job);
        return false;
      }
      if (job.url === null || job.headers === null || job.artifactId === null) return false;
      const artifactId = job.artifactId;
      updateItem(job.runCaseId, job.localId, {
        phase: 'uploading',
        progress: job.sameOrigin ? null : 0,
        artifactId,
      });
      const size = job.file.size;
      const outcome = await store.data.send({
        url: job.url,
        headers: job.headers,
        body: job.file,
        signal,
        onProgress: (sentBytes) => {
          if (signal.aborted || job.sameOrigin) return;
          const percent = size > 0 ? Math.min(100, Math.floor((sentBytes / size) * 100)) : 100;
          updateItem(job.runCaseId, job.localId, {
            phase: 'uploading',
            progress: percent,
            artifactId,
          });
        },
      });
      if (signal.aborted) return false;
      if (outcome.kind === 'sent') {
        job.resume = 'complete';
        return true;
      }
      if (outcome.kind === 'refused') {
        toFailed(job, problemOf('failed', `storage_${outcome.status}`));
      } else if (outcome.kind === 'stalled') {
        toFailed(job, problemOf('failed', 'storage_stalled'));
      } else if (outcome.kind === 'blocked') {
        toFailed(job, problemOf('failed', 'storage_blocked'));
      }
      job.resume = 'send';
      return false;
    }

    async function confirmUpload(
      runId: string,
      job: UploadJob,
      signal: AbortSignal,
    ): Promise<void> {
      if (job.artifactId === null) return;
      updateItem(job.runCaseId, job.localId, {
        phase: 'scanning',
        progress: null,
        artifactId: job.artifactId,
      });
      const key = job.completeIntent.keyFor({
        runId,
        runCaseId: job.runCaseId,
        artifactId: job.artifactId,
      });
      const answer = await store.data.complete(runId, job.runCaseId, job.artifactId, key, signal);
      if (signal.aborted) return;
      job.completeIntent.settle(null);
      if (answer.state === 'rejected') {
        job.resume = 'url';
        const item = updateItem(job.runCaseId, job.localId, {
          phase: 'refused',
          progress: null,
          artifactId: job.artifactId,
          problem: problemOf('rejected', answer.failure_code),
        });
        settleWith(job, item);
        return;
      }
      const item = updateItem(job.runCaseId, job.localId, {
        phase: 'ready',
        progress: null,
        artifactId: job.artifactId,
        ...(answer.scan_state === 'pending' ? { scanPending: true } : {}),
      });
      settleWith(job, item);
    }

    const resumeOf = (job: UploadJob): UploadJob['resume'] => job.resume;

    async function runJob(job: UploadJob): Promise<void> {
      const runId = store.runId();
      if (runId === null) return;
      job.abort = new AbortController();
      const { signal } = job.abort;
      try {
        if (resumeOf(job) === 'url') {
          await prepareUpload(runId, job, signal);
          if (signal.aborted || resumeOf(job) !== 'send') return;
        }
        if (resumeOf(job) === 'send') {
          const sent = await transfer(job, signal);
          if (signal.aborted || !sent) return;
        }
        if (resumeOf(job) === 'complete') await confirmUpload(runId, job, signal);
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        handleFailure(job, error.error);
      }
    }

    function abortJobs(runCaseId?: string): void {
      for (const [localId, job] of store.io.jobs) {
        if (runCaseId !== undefined && job.runCaseId !== runCaseId) continue;
        job.abort.abort();
        store.io.jobs.delete(localId);
      }
    }

    return {
      /** Points the files pipeline at one run and its run-store handlers; `null` clears it. */
      bind(runId: string | null, handlers: ManualRunFilesHandlers | null): void {
        abortJobs();
        store.io.downloadAbort?.abort();
        store.io.downloadAbort = null;
        store.io.handlers = handlers;
        store.io.seq = 0;
        patchState(store, { ...EMPTY_FILES, runId });
      },

      files(runCaseId: string): readonly FileItem[] {
        return items(runCaseId);
      },

      /** Stages chosen files for the next result; an 11th file is refused with no request. */
      add(runCaseId: string, files: readonly File[]): void {
        const existing = items(runCaseId);
        const additions: FileItem[] = [];
        const started: UploadJob[] = [];
        let limitHit = false;
        for (const file of files) {
          if (existing.length + additions.length >= FILE_MAX) {
            limitHit = true;
            break;
          }
          const localId = `file-${++store.io.seq}`;
          const kind = fileKindFor(file);
          if (kind === null) {
            additions.push({
              localId,
              name: file.name,
              bytes: file.size,
              kind: null,
              phase: 'refused',
              progress: null,
              problem: problemOf('type_not_allowed'),
            });
            continue;
          }
          if (file.size === 0) {
            additions.push({
              localId,
              name: file.name,
              bytes: file.size,
              kind,
              phase: 'refused',
              progress: null,
              problem: problemOf('empty'),
            });
            continue;
          }
          additions.push({
            localId,
            name: file.name,
            bytes: file.size,
            kind,
            phase: 'selecting',
            progress: null,
          });
          const job: UploadJob = {
            file,
            runCaseId,
            localId,
            kind,
            mediaType: mediaTypeOf(file),
            abort: new AbortController(),
            resume: 'url',
            uploadIntent: new KeyedIntent(),
            completeIntent: new KeyedIntent(),
            artifactId: null,
            url: null,
            headers: null,
            expiresAt: null,
            sameOrigin: false,
          };
          store.io.jobs.set(localId, job);
          started.push(job);
        }
        patchState(store, {
          byCase: { ...store.byCase(), [runCaseId]: [...existing, ...additions] },
          limitNotice: limitHit
            ? { runCaseId, max: FILE_MAX }
            : store.limitNotice()?.runCaseId === runCaseId
              ? null
              : store.limitNotice(),
        });
        for (const job of started) void runJob(job);
      },

      remove(localId: string): void {
        const job = store.io.jobs.get(localId);
        let runCaseId = job?.runCaseId ?? null;
        if (job !== undefined) {
          job.abort.abort();
          store.io.jobs.delete(localId);
        }
        if (runCaseId === null) {
          for (const [caseId, list] of Object.entries(store.byCase())) {
            if (list.some((item) => item.localId === localId)) {
              runCaseId = caseId;
              break;
            }
          }
        }
        if (runCaseId === null) return;
        const caseId = runCaseId;
        const remaining = items(caseId).filter((item) => item.localId !== localId);
        patchState(store, {
          byCase: { ...store.byCase(), [caseId]: remaining },
          ...(store.limitNotice()?.runCaseId === caseId ? { limitNotice: null } : {}),
        });
      },

      /** Retries a failed, expired or unavailable file; an expired link takes a new request. */
      retry(localId: string): void {
        const job = store.io.jobs.get(localId);
        if (job === undefined) return;
        const item = failedItem(job.runCaseId, localId);
        if (item === null) return;
        if (item.phase !== 'failed' && item.phase !== 'expired' && item.phase !== 'unavailable') {
          return;
        }
        if (item.phase === 'expired' || item.phase === 'unavailable') {
          job.uploadIntent.settle(null);
          job.completeIntent.settle(null);
          job.resume = 'url';
          job.url = null;
          job.headers = null;
          job.artifactId = null;
          job.expiresAt = null;
        }
        updateItem(job.runCaseId, localId, { phase: 'selecting', progress: null });
        void runJob(job);
      },

      /** The artifact ids of the ready files of one case, in staged order. */
      readyIds(runCaseId: string): readonly string[] {
        const ready: string[] = [];
        for (const item of items(runCaseId)) {
          if (isReadyFile(item) && item.artifactId !== undefined) ready.push(item.artifactId);
        }
        return ready;
      },

      /** How many files still block recording for this case. */
      blocking(runCaseId: string): number {
        return items(runCaseId).filter((item) => FILE_BLOCKING[item.phase] === true).length;
      },

      /** Marks the staged files of one case unusable after the server refused their ids. */
      markUnavailable(runCaseId: string): void {
        const list = items(runCaseId);
        if (list.length === 0) return;
        const changed = list.map((item): FileItem =>
          item.artifactId === undefined || item.phase === 'refused'
            ? item
            : {
                ...item,
                phase: 'unavailable',
                progress: null,
                problem: problemOf('unavailable', 'artifact_unavailable'),
              },
        );
        for (const job of store.io.jobs.values()) {
          if (job.runCaseId === runCaseId) job.resume = 'url';
        }
        patchState(store, { byCase: { ...store.byCase(), [runCaseId]: changed } });
      },

      /** Drops one case's staged files (after a saved result, or leaving the case). */
      clear(runCaseId: string): void {
        abortJobs(runCaseId);
        const byCase = { ...store.byCase() };
        delete byCase[runCaseId];
        patchState(store, {
          byCase,
          ...(store.limitNotice()?.runCaseId === runCaseId ? { limitNotice: null } : {}),
        });
      },

      /** Fetches a download URL on press only and hands it to the browser once, in a new tab. */
      async download(artifactId: string): Promise<void> {
        store.io.downloadAbort?.abort();
        const abort = new AbortController();
        store.io.downloadAbort = abort;
        const { signal } = abort;
        patchState(store, {
          downloading: artifactId,
          downloadProblem: null,
          downloadStarted: null,
        });
        try {
          const answer = await store.data.getArtifactDownloadUrl(artifactId, signal);
          if (signal.aborted) return;
          patchState(store, { downloading: null, downloadStarted: artifactId });
          deliver(answer.download_url, store.document);
          store.io.handlers?.onDownloadStarted();
        } catch (error) {
          if (signal.aborted) return;
          if (!isApiRequestError(error)) throw error;
          patchState(store, { downloading: null, downloadProblem: downloadProblemOf(error.error) });
        }
      },

      abortAll(): void {
        abortJobs();
        store.io.downloadAbort?.abort();
        store.io.downloadAbort = null;
      },

      clearDownloadProblem(): void {
        patchState(store, { downloadProblem: null });
      },
    };
  }),
  withHooks((store) => ({
    onDestroy: () => store.abortAll(),
  })),
);
