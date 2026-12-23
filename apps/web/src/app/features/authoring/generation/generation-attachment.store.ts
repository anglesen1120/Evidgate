// One requirement attachment at a time: checksum -> upload URL -> transfer -> complete -> scan.
// The signed URL lives only inside the transfer step, never in state. What the attachment adds to
// the generation input is reported to the flow store after every change.
import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { AuthoringInputUploadPolicy, CreateIntakeRequest } from '@evidgate/sdk';

import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { abortableDelay } from '../../../shared/time/abortable-delay';
import { attachmentAnnouncement } from './generation-attachment-messages';
import {
  canRetry,
  classifyFile,
  intakeKindOf,
  problemFromError,
  problemOf,
  sha256Of,
  type AttachmentFile,
  type AttachmentKind,
  type AttachmentPhase,
  type AttachmentProblem,
} from './generation-attachment-models';
import { GenerationFlowStore } from './generation-flow.store';

export const SCAN_POLL_MS = 2_000;
export const SCAN_POLL_MAX = 30;

type Step = 'upload' | 'complete' | 'scan';

interface Job {
  readonly file: File;
  readonly kind: AttachmentKind;
  readonly mediaType: string;
}

/** What the pipeline holds outside the signal graph: none of it is rendered. */
interface PipelineIo {
  job: Job | null;
  /** The step a retry resumes from. */
  resume: Step;
  abort: AbortController;
  readonly uploadIntent: KeyedIntent;
  readonly completeIntent: KeyedIntent;
  readonly referenceIntent: KeyedIntent;
}

function createIo(): PipelineIo {
  return {
    job: null,
    resume: 'upload',
    abort: new AbortController(),
    uploadIntent: new KeyedIntent(),
    completeIntent: new KeyedIntent(),
    referenceIntent: new KeyedIntent(),
  };
}

interface AttachmentState {
  readonly projectId: string | null;
  readonly phase: AttachmentPhase;
  readonly file: AttachmentFile | null;
  readonly sentBytes: number;
  readonly artifactId: string | null;
  readonly problem: AttachmentProblem | null;
  /** The intake that keeps an image as a reference; documents get theirs when analysed. */
  readonly reference: 'none' | 'recording' | 'recorded' | 'failed';
  /** How the last file left, so that the empty attachment can say what happened. */
  readonly dropped: 'cancelled' | 'removed' | null;
}

const EMPTY_ATTACHMENT = {
  phase: 'empty',
  file: null,
  sentBytes: 0,
  artifactId: null,
  problem: null,
  reference: 'none',
  dropped: null,
} as const satisfies Omit<AttachmentState, 'projectId'>;

const BUSY: Partial<Record<AttachmentPhase, true>> = {
  preparing: true,
  uploading: true,
  completing: true,
  scanning: true,
  cancelling: true,
};

/** One key per intent: an identical retry reuses it until the server answered for good. */
async function keyed<T>(
  intent: KeyedIntent,
  request: unknown,
  send: (key: string) => Promise<T>,
): Promise<T> {
  const key = intent.keyFor(request);
  try {
    const answer = await send(key);
    intent.settle(null);
    return answer;
  } catch (error) {
    if (isApiRequestError(error)) intent.settle(error.error);
    throw error;
  }
}

export const GenerationAttachmentStore = signalStore(
  withState<AttachmentState>({ projectId: null, ...EMPTY_ATTACHMENT }),
  withProps(() => ({
    data: inject(AuthoringAttachmentDataService),
    intakes: inject(AuthoringGenerationDataService),
    flow: inject(GenerationFlowStore),
    retryWait: createRetryAfterWait(),
    io: createIo(),
  })),
  withComputed((store) => {
    /** The server could not extract text from this upload. */
    const extractionFailed = computed(() => {
      const extraction = store.flow.extraction();
      return extraction !== null && extraction.artifactId === store.artifactId();
    });
    return {
      extractionFailed,
      busy: computed(() => BUSY[store.phase()] === true),
      /** Bytes are on their way: leaving now loses the upload. */
      transferring: computed(() => {
        const phase = store.phase();
        return phase === 'preparing' || phase === 'uploading' || phase === 'completing';
      }),
      /** The line a screen reader hears for the current step or outcome. */
      announcement: computed(() =>
        attachmentAnnouncement(
          {
            phase: store.phase(),
            reason: store.problem()?.reason ?? null,
            image: store.file()?.kind === 'requirement_image',
            recordFailed: store.reference() === 'failed',
            extractionFailed: extractionFailed(),
            dropped: store.dropped(),
          },
          store.flow.locale(),
        ),
      ),
    };
  }),
  withMethods((store) => {
    function set(changes: Partial<AttachmentState>): void {
      patchState(store, changes);
      const phase = store.phase();
      const file = store.file();
      const artifactId = store.artifactId();
      store.flow.setAttachment(
        BUSY[phase] === true || store.problem()?.reason === 'scan_delayed',
        phase === 'ready' && file?.kind === 'requirement_document' && artifactId !== null
          ? { artifactId, kind: intakeKindOf(file.mediaType) }
          : null,
      );
    }

    function fail(problem: AttachmentProblem): void {
      if (problem.retryAfterSeconds !== null) store.retryWait.start(problem.retryAfterSeconds);
      set({ phase: 'failed', problem });
    }

    function discard(): void {
      store.io.abort.abort();
      store.io.job = null;
      store.io.uploadIntent.settle(null);
      store.io.completeIntent.settle(null);
      store.io.referenceIntent.settle(null);
      store.retryWait.clear();
      set(EMPTY_ATTACHMENT);
    }

    function drop(dropped: 'cancelled' | 'removed'): void {
      discard();
      patchState(store, { dropped });
    }

    /** The new upload's id once storage holds its bytes; null when it was stopped or failed. */
    async function transfer(
      projectId: string,
      job: Job,
      signal: AbortSignal,
    ): Promise<string | null> {
      store.io.resume = 'upload';
      set({ phase: 'preparing', problem: null, sentBytes: 0, artifactId: null, reference: 'none' });
      let sha256: string;
      try {
        sha256 = await sha256Of(job.file);
      } catch {
        if (!signal.aborted) fail(problemOf('read_failed'));
        return null;
      }
      if (signal.aborted) return null;
      const body = {
        kind: job.kind,
        media_type: job.mediaType,
        bytes: job.file.size,
        sha256,
        file_name: job.file.name,
      };
      const upload = await keyed(store.io.uploadIntent, { projectId, body }, (key) =>
        store.data.requestUpload(projectId, body, key, signal),
      );
      if (signal.aborted) return null;
      set({ phase: 'uploading' });
      const outcome = await store.data.send({
        url: upload.upload_url,
        headers: upload.required_headers,
        body: job.file,
        signal,
        onProgress: (sentBytes) => {
          if (!signal.aborted) patchState(store, { sentBytes });
        },
      });
      if (signal.aborted) return null;
      if (outcome.kind === 'sent') {
        patchState(store, { artifactId: upload.artifact_id, sentBytes: job.file.size });
        return upload.artifact_id;
      }
      if (outcome.kind === 'refused') {
        fail(problemOf('storage_refused', { code: `HTTP ${outcome.status}` }));
      } else {
        fail(problemOf(outcome.kind === 'stalled' ? 'storage_stalled' : 'storage_blocked'));
      }
      return null;
    }

    async function confirm(
      projectId: string,
      artifactId: string,
      signal: AbortSignal,
    ): Promise<boolean> {
      store.io.resume = 'complete';
      set({ phase: 'completing', problem: null });
      const answer = await keyed(store.io.completeIntent, { projectId, artifactId }, (key) =>
        store.data.complete(projectId, artifactId, key, signal),
      );
      if (signal.aborted) return false;
      if (answer.state === 'rejected') {
        fail(problemOf('rejected', { code: answer.failure_code }));
        return false;
      }
      return true;
    }

    async function recordReference(
      projectId: string,
      artifactId: string,
      signal: AbortSignal,
    ): Promise<void> {
      patchState(store, { reference: 'recording' });
      const body: CreateIntakeRequest = { kind: 'image', artifact_id: artifactId };
      try {
        await keyed(store.io.referenceIntent, { projectId, body }, (key) =>
          store.intakes.createIntake(projectId, body, key, signal),
        );
        if (!signal.aborted) patchState(store, { reference: 'recorded' });
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, { reference: 'failed' });
      }
    }

    async function awaitScan(
      projectId: string,
      artifactId: string,
      signal: AbortSignal,
    ): Promise<void> {
      store.io.resume = 'scan';
      set({ phase: 'scanning', problem: null });
      for (let n = 0; n < SCAN_POLL_MAX; n += 1) {
        if (n > 0 && !(await abortableDelay(SCAN_POLL_MS, signal))) return;
        const view = await store.data.read(projectId, artifactId, signal);
        if (signal.aborted) return;
        const refused =
          view.state === 'rejected' ||
          view.state === 'pending_delete' ||
          view.state === 'deleted' ||
          view.scan_state === 'flagged';
        if (refused) {
          fail(problemOf('rejected', { code: view.failure_code }));
          return;
        }
        if (view.scan_state === 'clean') {
          set({ phase: 'ready' });
          if (store.file()?.kind === 'requirement_image') {
            await recordReference(projectId, artifactId, signal);
          }
          return;
        }
      }
      fail(problemOf('scan_delayed'));
    }

    async function run(from: Step): Promise<void> {
      const job = store.io.job;
      const projectId = store.projectId();
      if (job === null || projectId === null) return;
      store.io.abort.abort();
      const abort = new AbortController();
      store.io.abort = abort;
      const { signal } = abort;
      try {
        const artifactId =
          from === 'upload' ? await transfer(projectId, job, signal) : store.artifactId();
        if (artifactId === null) return;
        if (from !== 'scan' && !(await confirm(projectId, artifactId, signal))) return;
        await awaitScan(projectId, artifactId, signal);
      } catch (error) {
        if (signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        fail(problemFromError(error.error));
      } finally {
        // The cancelled run has stopped: only now is the attachment gone.
        if (store.io.abort === abort && store.phase() === 'cancelling') drop('cancelled');
      }
    }

    return {
      configure(projectId: string): void {
        const previous = store.projectId();
        if (previous !== null && previous !== projectId) discard();
        patchState(store, { projectId });
      },
      /** Replaces the attachment with one chosen file, judged against the server's policy. */
      choose(file: File, policy: AuthoringInputUploadPolicy): void {
        discard();
        const verdict = classifyFile(policy, file);
        const chosen: AttachmentFile = {
          name: file.name,
          bytes: file.size,
          mediaType: verdict.mediaType,
          kind: verdict.ok ? verdict.kind : null,
        };
        if (!verdict.ok) {
          set({ phase: 'failed', file: chosen, problem: verdict.problem });
          return;
        }
        store.io.job = { file, kind: verdict.kind, mediaType: verdict.mediaType };
        patchState(store, { file: chosen });
        void run('upload');
      },
      cancel(): void {
        if (!store.busy() || store.phase() === 'cancelling') return;
        set({ phase: 'cancelling' });
        store.io.abort.abort();
      },
      retry(): void {
        const problem = store.problem();
        if (problem === null || !canRetry(problem) || !store.retryWait.ready()) return;
        void run(store.io.resume);
      },
      /** Sends the same file as a new upload, for a feature node the old one cannot serve. */
      uploadAgain(): void {
        if (!store.busy()) void run('upload');
      },
      retryReference(): void {
        const projectId = store.projectId();
        const artifactId = store.artifactId();
        if (store.reference() !== 'failed' || projectId === null || artifactId === null) return;
        void recordReference(projectId, artifactId, store.io.abort.signal);
      },
      remove: (): void => drop('removed'),
      /** How the last file left is said once, not again after the user has moved on. */
      forgetDropped(): void {
        patchState(store, { dropped: null });
      },
      dispose(): void {
        store.io.abort.abort();
        store.io.job = null;
        store.retryWait.clear();
      },
    };
  }),
  withHooks({
    onDestroy: (store) => store.dispose(),
  }),
);
