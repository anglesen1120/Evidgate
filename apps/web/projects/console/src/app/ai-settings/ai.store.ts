// What the AI screen holds beside its settings groups, and the platform switch command. Component
// scoped. A refused or unanswered command is never sent again by itself.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';

import { OperatorApi, unreadableAnswer } from '../api/operator-api';
import { type PublishFailure, publishFailure, sessionUnchecked } from '../settings/publish-failure';
import type { ScreenState } from '../settings/settings.store';
import { type AiOverview, readAiOverviewWire, readSwitchWire, type SwitchMode } from './ai-wire';

/** `changed`: the switch moved before the command arrived, so the command did nothing. */
export type SwitchNotice = 'stopped' | 'restored' | 'changed';

interface AiState {
  readonly screen: ScreenState;
  readonly overview: AiOverview | null;
  /** The session is being read before the confirmation opens, or the command is under way. */
  readonly busy: boolean;
  readonly reauth: boolean;
  readonly notice: SwitchNotice | null;
  readonly failure: PublishFailure | null;
}

const INITIAL: AiState = {
  screen: { status: 'loading' },
  overview: null,
  busy: false,
  reauth: false,
  notice: null,
  failure: null,
};

function commandFailure(error: ApiError): PublishFailure {
  const failure = publishFailure(error);
  if (error.kind === 'forbidden') {
    return {
      ...failure,
      message: $localize`:@@console.ai.switch-forbidden:This account may not stop or restore AI. Nothing changed.`,
    };
  }
  if (error.code === 'mode_not_available') {
    return {
      ...failure,
      message: $localize`:@@console.ai.switch-mode-unavailable:The server does not offer that mode. Nothing changed.`,
    };
  }
  const wait = error.retryAfterSeconds;
  if (error.status === 503 && wait !== null) {
    return {
      ...failure,
      message: $localize`:@@console.ai.switch-busy:The server is busy, so nothing changed. Wait ${wait}:seconds: seconds, then try again.`,
    };
  }
  return failure.unconfirmed
    ? {
        ...failure,
        message: $localize`:@@console.ai.switch-unconfirmed:The server did not confirm the command, so AI may or may not have changed. Read the current state before trying again.`,
      }
    : failure;
}

export const AiStore = signalStore(
  withState(INITIAL),
  withMethods((store, api = inject(OperatorApi)) => {
    const read = async (): Promise<void> => {
      try {
        const { value } = await api.call('GET', '/ai', readAiOverviewWire);
        patchState(store, { overview: value, screen: { status: 'ready' } });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        patchState(store, { screen: { status: 'failed', error: failure.error } });
      }
    };

    const refused = async (error: ApiError): Promise<void> => {
      if (error.code === 'sign_in_required') {
        patchState(store, { reauth: true });
      } else if (error.kind === 'precondition_failed') {
        await read();
        patchState(store, { notice: 'changed' });
      } else if (error.kind !== 'unauthenticated') {
        patchState(store, { failure: commandFailure(error) });
      }
    };

    return {
      async load(): Promise<void> {
        patchState(store, { screen: { status: 'loading' }, notice: null, failure: null });
        await read();
      },
      /** After an unanswered command: the server's state again. */
      async reread(): Promise<void> {
        patchState(store, { notice: null, failure: null });
        await read();
      },
      /** Asked before the confirmation; `false` means no command may be offered. */
      async confirmRecentSignIn(): Promise<boolean> {
        patchState(store, { busy: true, notice: null, failure: null });
        try {
          const { signedInRecently } = await api.readSession();
          if (!signedInRecently) patchState(store, { reauth: true });
          return signedInRecently;
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          if (failure.error.kind !== 'unauthenticated') {
            patchState(store, { failure: sessionUnchecked(failure.error) });
          }
          return false;
        } finally {
          patchState(store, { busy: false });
        }
      },
      async setMode(mode: SwitchMode, reason: string): Promise<void> {
        const overview = store.overview();
        if (overview === null || store.busy()) return;
        patchState(store, { busy: true, notice: null, failure: null });
        try {
          const answer = await api.call('POST', '/healing/switch', readSwitchWire, {
            body: reason === '' ? { mode } : { mode, reason },
            etag: overview.systemSwitch.etag,
          });
          // Without the new ETag the next command would be refused as stale.
          if (answer.etag === null) {
            await refused(unreadableAnswer(200));
            return;
          }
          patchState(store, {
            overview: { ...overview, systemSwitch: { ...answer.value, etag: answer.etag } },
            notice: mode === 'disabled' ? 'stopped' : 'restored',
          });
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          await refused(failure.error);
        } finally {
          patchState(store, { busy: false });
        }
      },
      closeReauth(): void {
        patchState(store, { reauth: false });
      },
    };
  }),
);

export type AiStore = InstanceType<typeof AiStore>;
