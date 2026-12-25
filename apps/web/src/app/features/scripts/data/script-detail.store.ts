// One generated script on screen: its detail and ETag, the stored source the person asked to read,
// and the four writes offered on served fields. It is provided by the dialog, so closing the dialog
// destroys the source text with it.
//
// A write quotes the source and ETag that were on screen when the person acted, and carries one
// intent per action: the same key retries an action whose answer never came, while any definitive
// answer drops the key so the next action is a fresh one.
import { computed, inject } from '@angular/core';
import { patchState, signalStore, withComputed, withMethods, withState } from '@ngrx/signals';

import { GeneratedScriptsDataService } from '../../../core/data/generated-scripts-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createIntent, type Intent } from '../../../core/http/intent';
import type { ScriptDetail, ScriptRetireReason } from './script-model';

export type ScriptAction = 'approve' | 'check' | 'activate' | 'retire';
export type ScriptDetailStatus = 'loading' | 'ready' | 'error';
export type ScriptSourceStatus = 'closed' | 'loading' | 'shown' | 'error';

export interface ScriptSource {
  readonly text: string;
  readonly contentHash: string;
  readonly etag: string;
}

export type ScriptOutcome =
  | { readonly kind: 'done'; readonly action: ScriptAction; readonly changed: boolean }
  | { readonly kind: 'stale'; readonly action: ScriptAction; readonly error: ApiError | null }
  | { readonly kind: 'refused'; readonly action: ScriptAction; readonly error: ApiError }
  | { readonly kind: 'unknown'; readonly action: ScriptAction; readonly error: ApiError };

interface ScriptDetailState {
  projectId: string | null;
  scriptId: string | null;
  status: ScriptDetailStatus;
  script: ScriptDetail | null;
  etag: string | null;
  loadError: ApiError | null;
  sourceStatus: ScriptSourceStatus;
  source: ScriptSource | null;
  sourceError: ApiError | null;
  pending: ScriptAction | null;
  outcome: ScriptOutcome | null;
}

const INITIAL_STATE: ScriptDetailState = {
  projectId: null,
  scriptId: null,
  status: 'loading',
  script: null,
  etag: null,
  loadError: null,
  sourceStatus: 'closed',
  source: null,
  sourceError: null,
  pending: null,
  outcome: null,
};

const CLOSED_SOURCE = {
  sourceStatus: 'closed' as const,
  source: null,
  sourceError: null,
};

/** 412, or a 422 naming the hashed source, means the text on screen is no longer the stored one. */
export function isStaleFailure(failure: ApiError): boolean {
  if (failure.kind === 'precondition_failed') return true;
  return (
    failure.kind === 'validation' &&
    (failure.code === 'hash_mismatch' ||
      failure.details.some((detail) => detail.reason === 'hash_mismatch'))
  );
}

/**
 * True when the answer does not say whether the write happened: no answer at all, or a server or
 * gateway fault. Only a 503 carrying the server's own error envelope is a refusal.
 */
function isLostAnswer(failure: ApiError): boolean {
  if (failure.kind === 'network' || failure.kind === 'timeout') return true;
  return failure.status >= 500 && !(failure.status === 503 && failure.code !== 'envelope_missing');
}

export function outcomeOf(action: ScriptAction, failure: ApiError): ScriptOutcome {
  if (isStaleFailure(failure)) return { kind: 'stale', action, error: failure };
  if (isLostAnswer(failure)) return { kind: 'unknown', action, error: failure };
  return { kind: 'refused', action, error: failure };
}

/** A retryable or unanswered failure keeps its intent so a retry repeats the same key. */
function retryKeepsIntent(failure: ApiError): boolean {
  return failure.retryable || isLostAnswer(failure);
}

/** Only the state writes report `changed`; approve always stores a revision. */
function changedOf(action: ScriptAction, result: unknown): boolean {
  if (action === 'approve') return true;
  return (
    typeof result === 'object' && result !== null && 'changed' in result && result.changed === true
  );
}

export const ScriptDetailStore = signalStore(
  withState<ScriptDetailState>(INITIAL_STATE),
  withComputed(({ source, etag }) => ({
    sourceCurrent: computed(() => {
      const shown = source();
      const current = etag();
      return shown !== null && current !== null && shown.etag === current;
    }),
  })),
  withMethods((store) => {
    const data = inject(GeneratedScriptsDataService);
    let newestDetail = 0;
    let newestSource = 0;
    let newestWrite = 0;
    let detailController: AbortController | null = null;
    let sourceController: AbortController | null = null;
    const intents = new Map<string, { signature: string; intent: Intent }>();

    function abortDetail(): void {
      detailController?.abort();
      detailController = null;
    }

    function abortSource(): void {
      sourceController?.abort();
      sourceController = null;
    }

    function ownedDetail(sequence: number, controller: AbortController): boolean {
      return sequence === newestDetail && !controller.signal.aborted;
    }

    async function readDetail(mode: 'open' | 'reload' | 'refresh'): Promise<void> {
      const projectId = store.projectId();
      const scriptId = store.scriptId();
      if (projectId === null || scriptId === null) return;
      abortDetail();
      const controller = new AbortController();
      detailController = controller;
      const sequence = ++newestDetail;
      patchState(store, { loadError: null });
      try {
        const head = await data.read(projectId, scriptId, controller.signal);
        if (!ownedDetail(sequence, controller)) return;
        if (store.projectId() !== projectId || store.scriptId() !== scriptId) return;
        const shown = store.source();
        const sourceStale = mode === 'refresh' && shown !== null && shown.etag !== head.etag;
        if (sourceStale) {
          newestSource += 1;
          abortSource();
        }
        patchState(store, {
          status: 'ready',
          script: head.script,
          etag: head.etag,
          ...(sourceStale ? CLOSED_SOURCE : {}),
        });
      } catch (error: unknown) {
        if (!ownedDetail(sequence, controller)) return;
        if (!isApiRequestError(error)) throw error;
        patchState(
          store,
          store.script() === null
            ? { status: 'error', loadError: error.error }
            : { loadError: error.error },
        );
      } finally {
        if (detailController === controller) detailController = null;
      }
    }

    async function readSource(): Promise<void> {
      const projectId = store.projectId();
      const scriptId = store.scriptId();
      if (projectId === null || scriptId === null) return;
      abortSource();
      const controller = new AbortController();
      sourceController = controller;
      const sequence = ++newestSource;
      patchState(store, { sourceStatus: 'loading', sourceError: null });
      try {
        const answer = await data.content(projectId, scriptId, controller.signal);
        if (sequence !== newestSource || controller.signal.aborted) return;
        if (store.projectId() !== projectId || store.scriptId() !== scriptId) return;
        patchState(store, {
          sourceStatus: 'shown',
          source: {
            text: answer.content.content,
            contentHash: answer.content.content_hash,
            etag: answer.etag,
          },
        });
      } catch (error: unknown) {
        if (sequence !== newestSource || controller.signal.aborted) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, {
          sourceStatus: 'error',
          source: null,
          sourceError: error.error,
        });
      } finally {
        if (sourceController === controller) sourceController = null;
      }
    }

    function intentFor(key: string, signature: string): Intent {
      const held = intents.get(key);
      if (held !== undefined && held.signature === signature) return held.intent;
      const intent = createIntent();
      intents.set(key, { signature, intent });
      return intent;
    }

    async function write(
      action: ScriptAction,
      signature: string,
      call: (intent: Intent) => Promise<unknown>,
    ): Promise<void> {
      const projectId = store.projectId();
      const scriptId = store.scriptId();
      if (projectId === null || scriptId === null || store.pending() !== null) return;
      const key = `${projectId}\u0000${scriptId}\u0000${action}`;
      const intent = intentFor(key, signature);
      const attempt = ++newestWrite;
      patchState(store, { pending: action, outcome: null });
      const owned = (): boolean =>
        attempt === newestWrite && store.projectId() === projectId && store.scriptId() === scriptId;
      try {
        const result = await call(intent);
        intents.delete(key);
        if (!owned()) return;
        const changed = changedOf(action, result);
        patchState(store, { pending: null, outcome: { kind: 'done', action, changed } });
        await readDetail('refresh');
      } catch (error: unknown) {
        if (!isApiRequestError(error)) {
          if (owned()) patchState(store, { pending: null });
          throw error;
        }
        const failure = error.error;
        if (!retryKeepsIntent(failure)) intents.delete(key);
        if (!owned()) return;
        patchState(store, { pending: null, outcome: outcomeOf(action, failure) });
      }
    }

    return {
      async open(projectId: string, scriptId: string): Promise<void> {
        abortDetail();
        abortSource();
        newestDetail += 1;
        newestSource += 1;
        newestWrite += 1;
        intents.clear();
        patchState(store, { ...INITIAL_STATE, projectId, scriptId, status: 'loading' });
        await readDetail('open');
      },
      /** Re-reads the detail, clears the last outcome and closes the source until opened again. */
      async reload(): Promise<void> {
        if (store.projectId() === null || store.scriptId() === null) return;
        newestSource += 1;
        abortSource();
        patchState(store, {
          ...CLOSED_SOURCE,
          outcome: null,
          loadError: null,
          ...(store.script() === null ? { status: 'loading' as const } : {}),
        });
        await readDetail('reload');
      },
      async showSource(): Promise<void> {
        if (store.script() === null) return;
        if (
          store.sourceStatus() === 'loading' ||
          (store.sourceStatus() === 'shown' && store.source() !== null)
        )
          return;
        await readSource();
      },
      hideSource(): void {
        newestSource += 1;
        abortSource();
        patchState(store, CLOSED_SOURCE);
      },
      /** Sends exactly the source hash and ETag of the text on screen; takes no argument. */
      async approve(): Promise<void> {
        const script = store.script();
        const source = store.source();
        if (store.pending() !== null || script === null) return;
        if (script.revision.state !== 'none' || script.state === 'retired') return;
        if (store.sourceStatus() !== 'shown' || source === null) return;
        if (!store.sourceCurrent()) {
          patchState(store, { outcome: { kind: 'stale', action: 'approve', error: null } });
          return;
        }
        const projectId = store.projectId();
        const scriptId = store.scriptId();
        if (projectId === null || scriptId === null) return;
        const etag = source.etag;
        const hash = source.contentHash;
        const signature = ['approve', projectId, scriptId, etag, hash].join('\u0000');
        await write('approve', signature, (intent) =>
          data.approve(projectId, scriptId, hash, etag, intent),
        );
      },
      async checkStability(): Promise<void> {
        const script = store.script();
        const etag = store.etag();
        const projectId = store.projectId();
        const scriptId = store.scriptId();
        if (store.pending() !== null || script === null || etag === null) return;
        if (projectId === null || scriptId === null || script.state === 'retired') return;
        const signature = ['check', projectId, scriptId, etag].join('\u0000');
        await write('check', signature, (intent) =>
          data.checkStability(projectId, scriptId, intent),
        );
      },
      async activate(): Promise<void> {
        const script = store.script();
        const etag = store.etag();
        const projectId = store.projectId();
        const scriptId = store.scriptId();
        if (store.pending() !== null || script === null || etag === null) return;
        if (projectId === null || scriptId === null) return;
        if (script.state !== 'draft' && script.state !== 'flaky') return;
        const signature = ['activate', projectId, scriptId, etag].join('\u0000');
        await write('activate', signature, (intent) =>
          data.activate(projectId, scriptId, etag, intent),
        );
      },
      async retire(reason: ScriptRetireReason): Promise<void> {
        const script = store.script();
        const etag = store.etag();
        const projectId = store.projectId();
        const scriptId = store.scriptId();
        if (store.pending() !== null || script === null || etag === null) return;
        if (projectId === null || scriptId === null || script.state !== 'flaky') return;
        const signature = ['retire', projectId, scriptId, etag, reason].join('\u0000');
        await write('retire', signature, (intent) =>
          data.retire(projectId, scriptId, reason, intent),
        );
      },
      dismissOutcome(): void {
        patchState(store, { outcome: null });
      },
      /** Leaves the screen: pending reads are aborted and the source text is dropped. */
      close(): void {
        abortDetail();
        abortSource();
        newestDetail += 1;
        newestSource += 1;
        newestWrite += 1;
        intents.clear();
        patchState(store, { ...INITIAL_STATE, sourceStatus: 'closed' });
      },
    };
  }),
);
