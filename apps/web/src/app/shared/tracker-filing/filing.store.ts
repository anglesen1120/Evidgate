// One filing of one failed result: choose a connection, read the server's preview, send it under
// one Idempotency-Key per confirmed press, and follow the server's answer. The dialog provides the
// store; nothing survives close or a project switch, and no issue text, key, URL or id is logged.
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
import { KeyedIntent } from '../../core/http/keyed-intent';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import { createRetryAfterWait } from '../../core/http/retry';
import {
  TrackerFilingDataService,
  type FilingOperation,
} from '../../core/data/tracker-filing-data.service';
import {
  dropsFilingData,
  filingRefusalOf,
  type FilingRefusal,
} from '../../core/data/tracker-filing-refusal';
import {
  sourceBody,
  toFilingPreview,
  type FilingAnswer,
  type FilingConnection,
  type FilingOutcome,
  type FilingPreview,
  type FilingSource,
} from './filing-model';

/** How often the store reads a `reserved` filing, and how many reads it makes before stopping. */
export const POLL_INTERVAL_MS = 2000;
export const POLL_LIMIT = 10;

export type FilingPhase =
  | { readonly kind: 'idle' }
  | { readonly kind: 'choose' }
  | { readonly kind: 'previewing' }
  | { readonly kind: 'preview_failed'; readonly refusal: FilingRefusal }
  | { readonly kind: 'confirm'; readonly preview: FilingPreview; readonly changed: boolean }
  | { readonly kind: 'sending' }
  /** `filing` is the answer a Check again was pressed on; a throttled check keeps it on screen. */
  | {
      readonly kind: 'send_failed';
      readonly refusal: FilingRefusal;
      readonly filing: FilingAnswer | null;
    }
  | { readonly kind: 'answer_lost' }
  | {
      readonly kind: 'result';
      readonly filing: FilingAnswer;
      readonly polling: boolean;
      /** A status read refused while polling stopped; kept so its own words stay on the result. */
      readonly refusal: FilingRefusal | null;
    };

interface FilingState {
  readonly epoch: number;
  readonly projectId: string | null;
  readonly source: FilingSource | null;
  readonly connections: readonly FilingConnection[];
  readonly chosen: string | null;
  readonly preview: FilingPreview | null;
  readonly phase: FilingPhase;
  /** An attempt of this press went unanswered, or was repeated: an issue may already exist. */
  readonly unanswered: boolean;
}

const EMPTY: FilingState = {
  epoch: 0,
  projectId: null,
  source: null,
  connections: [],
  chosen: null,
  preview: null,
  phase: { kind: 'idle' },
  unanswered: false,
};

const SERVER_STATE: Readonly<Record<FilingOperation['state'], FilingAnswer['state']>> = {
  reserved: 'reserved',
  created: 'created',
  linked: 'linked',
  link_failed: 'link_failed',
  unknown: 'unknown',
  refused: 'refused',
};

function isFiled(state: FilingAnswer['state']): boolean {
  return state === 'created' || state === 'linked';
}

/** The tracker holds the issue, with or without its link back to Evidgate. */
function issueExists(state: FilingAnswer['state']): boolean {
  return isFiled(state) || state === 'link_failed';
}

/** A closed refusal reason the server sent is kept only as text; the UI words the known six. */
function reasonOf(operation: FilingOperation): string | null {
  return operation.state === 'refused' ? operation.refusal_reason : null;
}

function answerOf(operation: FilingOperation, outcome: FilingOutcome | null): FilingAnswer {
  return {
    state: SERVER_STATE[operation.state],
    refusalReason: reasonOf(operation),
    issueKey: operation.issue_key,
    url: null,
    alreadyFiled: outcome === 'already_filed',
    outcome,
    operationId: operation.id,
  };
}

export const FilingStore = signalStore(
  withState(EMPTY),
  withProps(() => ({
    _data: inject(TrackerFilingDataService),
    _policy: inject(NarrowMutationPolicy),
    _keyed: new KeyedIntent(),
    _wait: createRetryAfterWait(),
    // Holders: a prop copied into a later block keeps the object, not a reassigned primitive.
    _preview: { abort: null as AbortController | null },
    // What the first answered attempt of this press said, and the last preview the viewer saw.
    _press: { alreadyFiled: false, seenHash: null as string | null },
    // A holder object: a top-level undefined-valued prop is dropped from the store's public type.
    _poll: {
      timer: undefined as ReturnType<typeof setTimeout> | undefined,
      count: 0,
      abort: null as AbortController | null,
    },
  })),
  withComputed((store) => ({
    /** True while a request is in flight or the server is still reserving the issue. */
    busy: computed(() => {
      const phase = store.phase();
      return (
        phase.kind === 'previewing' ||
        phase.kind === 'sending' ||
        (phase.kind === 'result' && phase.polling)
      );
    }),
    retryReady: store._wait.ready,
  })),
  withMethods((store) => {
    const stopPoll = (refusal: FilingRefusal | null = null): void => {
      clearTimeout(store._poll.timer);
      store._poll.timer = undefined;
      store._poll.abort?.abort();
      store._poll.abort = null;
      store._poll.count = 0;
      const phase = store.phase();
      if (phase.kind === 'result' && (phase.polling || refusal !== null)) {
        patchState(store, {
          phase: {
            kind: 'result',
            filing: phase.filing,
            polling: false,
            refusal: refusal ?? phase.refusal,
          },
        });
      }
    };
    const dropAll = (refusal: FilingRefusal, unanswered = store.unanswered()): void => {
      store._preview.abort?.abort();
      store._preview.abort = null;
      stopPoll();
      store._keyed.settle(null);
      const failed: FilingPhase = { kind: 'send_failed', refusal, filing: null };
      patchState(store, { preview: null, phase: failed, unanswered });
    };
    const lookupUrl = async (
      epoch: number,
      answer: FilingAnswer,
      trackerItemId: string | null,
    ): Promise<void> => {
      const projectId = store.projectId();
      if (!projectId || answer.issueKey === null || trackerItemId === null) return;
      const operationId = answer.operationId;
      const url = await store._data.issueUrl(projectId, answer.issueKey, trackerItemId);
      const phase = store.phase();
      if (store.epoch() !== epoch || phase.kind !== 'result') return;
      const current = store.phase();
      if (current.kind !== 'result' || current.filing.operationId !== operationId) return;
      patchState(store, {
        phase: {
          kind: 'result',
          polling: current.polling,
          filing: { ...current.filing, url },
          refusal: current.refusal,
        },
      });
    };
    const outcomeOf = (operation: FilingOperation): FilingOutcome | null => {
      if (!issueExists(SERVER_STATE[operation.state])) return null;
      if (store.unanswered()) return 'filed_neutral';
      return store._press.alreadyFiled ? 'already_filed' : 'created';
    };
    const schedulePoll = (epoch: number, operationId: string): void => {
      const projectId = store.projectId();
      if (!projectId || store._poll.count >= POLL_LIMIT) {
        stopPoll();
        return;
      }
      store._poll.count += 1;
      store._poll.timer = setTimeout(() => {
        store._poll.timer = undefined;
        void pollOnce(epoch, projectId, operationId);
      }, POLL_INTERVAL_MS);
    };
    const pollOnce = async (
      epoch: number,
      projectId: string,
      operationId: string,
    ): Promise<void> => {
      const controller = new AbortController();
      store._poll.abort = controller;
      try {
        const operation = await store._data.read(projectId, operationId, controller.signal);
        if (store.epoch() !== epoch || controller.signal.aborted || store.projectId() !== projectId)
          return;
        if (operation.state === 'reserved') {
          schedulePoll(epoch, operationId);
          return;
        }
        accept(epoch, operation);
      } catch (cause: unknown) {
        if (store.epoch() !== epoch || controller.signal.aborted) return;
        const refusal = filingRefusalOf(cause);
        if (!refusal) throw cause;
        // The filing was reserved, so the refusal must not read as "nothing was filed".
        if (dropsFilingData(refusal)) {
          dropAll(refusal, true);
          return;
        }
        if (refusal.kind === 'throttled') store._wait.start(refusal.retryAfterSeconds);
        stopPoll(refusal);
      } finally {
        if (store._poll.abort === controller) store._poll.abort = null;
      }
    };
    const accept = (epoch: number, operation: FilingOperation): void => {
      const outcome = outcomeOf(operation);
      const answer = answerOf(operation, outcome);
      if (operation.state === 'refused') {
        store._keyed.settle(null);
        patchState(store, { unanswered: false });
      }
      const next: FilingPhase = {
        kind: 'result',
        filing: answer,
        polling: operation.state === 'reserved',
        refusal: null,
      };
      if (operation.state === 'reserved') {
        patchState(store, { phase: next });
        const epochNow = store.epoch();
        if (epochNow === epoch) schedulePoll(epoch, operation.id);
        return;
      }
      // An answer ends this poll run: a later Check again starts its own bounded run.
      clearTimeout(store._poll.timer);
      store._poll.timer = undefined;
      store._poll.count = 0;
      patchState(store, { phase: next });
      if (issueExists(answer.state)) void lookupUrl(epoch, answer, operation.tracker_item_id);
    };
    const loadPreview = async (
      epoch: number,
      projectId: string,
      connectionId: string,
      forceChanged: boolean,
    ): Promise<void> => {
      store._preview.abort?.abort();
      const source = store.source();
      if (!source) return;
      const controller = new AbortController();
      store._preview.abort = controller;
      patchState(store, { phase: { kind: 'previewing' }, preview: null });
      try {
        const dto = await store._data.preview(
          projectId,
          { connectionId, source: sourceBody(source) },
          controller.signal,
        );
        if (store.epoch() !== epoch || controller.signal.aborted) return;
        const preview = toFilingPreview(connectionId, dto);
        const seen = store._press.seenHash;
        const changed = forceChanged || (seen !== null && seen !== preview.contentHash);
        store._press.seenHash = preview.contentHash;
        patchState(store, { preview, phase: { kind: 'confirm', preview, changed } });
      } catch (cause: unknown) {
        if (store.epoch() !== epoch || controller.signal.aborted) return;
        const refusal = filingRefusalOf(cause);
        if (!refusal) throw cause;
        if (dropsFilingData(refusal)) {
          dropAll(refusal);
          return;
        }
        if (refusal.kind === 'throttled') store._wait.start(refusal.retryAfterSeconds);
        patchState(store, { phase: { kind: 'preview_failed', refusal }, preview: null });
      } finally {
        if (store._preview.abort === controller) store._preview.abort = null;
      }
    };
    const sendFailed = async (
      epoch: number,
      projectId: string,
      preview: FilingPreview,
      refusal: FilingRefusal,
      filing: FilingAnswer | null,
    ): Promise<void> => {
      if (dropsFilingData(refusal)) {
        dropAll(refusal);
        return;
      }
      if (refusal.kind === 'lost') {
        patchState(store, { phase: { kind: 'answer_lost' }, unanswered: true });
        return;
      }
      if (refusal.kind === 'throttled') {
        store._wait.start(refusal.retryAfterSeconds);
        patchState(store, { phase: { kind: 'send_failed', refusal, filing } });
        return;
      }
      if (refusal.kind === 'preview_changed' || refusal.kind === 'superseded') {
        store._keyed.settle(null);
        patchState(store, { preview: null });
        await loadPreview(epoch, projectId, preview.connectionId, true);
        return;
      }
      // An unworded refusal of a repeated call keeps the key: the same call can be checked again.
      if (refusal.kind !== 'other' || !store.unanswered()) store._keyed.settle(null);
      patchState(store, { phase: { kind: 'send_failed', refusal, filing: null } });
    };
    const send = async (
      epoch: number,
      projectId: string,
      preview: FilingPreview,
    ): Promise<void> => {
      const source = store.source();
      if (!source) return;
      const body = { connectionId: preview.connectionId, source: sourceBody(source) };
      const key = store._keyed.keyFor({ ...body, content_hash: preview.contentHash });
      const before = store.phase();
      const filing =
        before.kind === 'result' || before.kind === 'send_failed' ? before.filing : null;
      patchState(store, { phase: { kind: 'sending' } });
      try {
        // A sent create is never aborted: the tracker may already hold the issue, and the
        // key/body stay on the intent for a Check again after a lost answer.
        const operation = await store._data.create(projectId, body, preview.contentHash, key);
        if (store.epoch() !== epoch || store.projectId() !== projectId) return;
        if (!store.unanswered() && operation.already_filed) store._press.alreadyFiled = true;
        accept(epoch, operation);
      } catch (cause: unknown) {
        if (store.epoch() !== epoch || store.projectId() !== projectId) return;
        const refusal = filingRefusalOf(cause);
        if (!refusal) throw cause;
        await sendFailed(epoch, projectId, preview, refusal, filing);
      }
    };
    const sendPreview = async (): Promise<void> => {
      const projectId = store.projectId();
      const preview = store.preview();
      if (!projectId || !preview) return;
      await send(store.epoch(), projectId, preview);
    };
    return { _sendPreview: sendPreview, _loadPreview: loadPreview, _pollOnce: pollOnce };
  }),
  withMethods((store) => ({
    /** Picks one of the connections that may file and reads its preview. */
    choose(connectionId: string): void {
      const projectId = store.projectId();
      const known = store.connections().some((item) => item.id === connectionId);
      if (!projectId || !known || store.busy()) return;
      store._keyed.settle(null);
      store._press.alreadyFiled = false;
      store._press.seenHash = null;
      patchState(store, { chosen: connectionId, preview: null, unanswered: false });
      void store._loadPreview(store.epoch(), projectId, connectionId, false);
    },
    /** Re-reads the preview of the chosen connection; a changed one needs a new confirmation. */
    reloadPreview(): void {
      const phase = store.phase();
      const projectId = store.projectId();
      const chosen = store.chosen();
      if (!projectId || !chosen || store.busy()) return;
      if (phase.kind === 'send_failed' && phase.refusal.kind === 'throttled') return;
      if (phase.kind === 'result' && phase.refusal?.kind === 'throttled') return;
      if (phase.kind === 'preview_failed' && phase.refusal.kind === 'throttled') {
        if (!store.retryReady()) return;
      }
      void store._loadPreview(store.epoch(), projectId, chosen, false);
    },
    /** Confirms the preview on screen: one create call per press, one Idempotency-Key per press. */
    async confirm(): Promise<void> {
      const phase = store.phase();
      if (store.busy() || !store.retryReady() || !store._policy.allowsMutation()) return;
      const allowed =
        phase.kind === 'confirm' || (phase.kind === 'result' && phase.filing.state === 'refused');
      if (!allowed) return;
      store._press.alreadyFiled = false;
      patchState(store, { unanswered: false });
      await store._sendPreview();
    },
    /** Repeats the create call of this press with the same key after a lost answer or unknown. */
    async checkAgain(): Promise<void> {
      const phase = store.phase();
      if (store.busy() || !store._policy.allowsMutation()) return;
      const allowed =
        phase.kind === 'answer_lost' ||
        (phase.kind === 'send_failed' && phase.refusal.kind === 'other' && store.unanswered()) ||
        (phase.kind === 'result' &&
          !phase.polling &&
          (phase.filing.state === 'unknown' ||
            phase.filing.state === 'link_failed' ||
            phase.filing.state === 'reserved'));
      if (!allowed) return;
      patchState(store, { unanswered: true });
      await store._sendPreview();
    },
    /** Retries a throttled send or status read once the Retry-After wait is over, or reloads a preview. */
    async retry(): Promise<void> {
      const phase = store.phase();
      if (!store.retryReady() || store.busy()) return;
      const projectId = store.projectId();
      if (phase.kind === 'result' && phase.refusal?.kind === 'throttled' && projectId) {
        patchState(store, {
          phase: { kind: 'result', filing: phase.filing, polling: true, refusal: null },
        });
        await store._pollOnce(store.epoch(), projectId, phase.filing.operationId);
        return;
      }
      if (!store._policy.allowsMutation()) return;
      if (phase.kind === 'send_failed' && phase.refusal.kind === 'throttled') {
        await store._sendPreview();
        return;
      }
      if (phase.kind === 'preview_failed') {
        const chosen = store.chosen();
        if (projectId && chosen) void store._loadPreview(store.epoch(), projectId, chosen, false);
      }
    },
    /** Ends the interaction: an in-flight preview, poll timer and status read write nothing after. */
    close(): void {
      store._preview.abort?.abort();
      store._preview.abort = null;
      clearTimeout(store._poll.timer);
      store._poll.timer = undefined;
      store._poll.abort?.abort();
      store._poll.abort = null;
      store._poll.count = 0;
      store._wait.clear();
      store._keyed.settle(null);
      store._press.alreadyFiled = false;
      store._press.seenHash = null;
      const idle: FilingPhase = { kind: 'idle' };
      patchState(store, {
        epoch: store.epoch() + 1,
        projectId: null,
        source: null,
        connections: [],
        chosen: null,
        preview: null,
        phase: idle,
        unanswered: false,
      });
    },
  })),
  withMethods((store) => ({
    /** Opens the dialog for one source and the connections that may file it. */
    start(projectId: string, source: FilingSource, connections: readonly FilingConnection[]): void {
      store.close();
      patchState(store, {
        epoch: store.epoch() + 1,
        projectId,
        source,
        connections: [...connections],
        chosen: null,
        preview: null,
        phase: { kind: connections.length === 0 ? 'idle' : 'choose' },
      });
      const only = connections[0];
      if (connections.length === 1 && only) store.choose(only.id);
    },
  })),
  withHooks((store) => ({
    onDestroy: () => store.close(),
  })),
);
