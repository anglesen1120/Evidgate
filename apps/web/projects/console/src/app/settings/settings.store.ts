// One settings screen: what the server holds, what has been typed, and what the last publish did.
// Component-scoped, so leaving the screen or losing the session drops all of it.

import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';

import { type CurrentSettings, OperatorApi } from '../api/operator-api';
import type { SettingsHistoryItem } from '../api/operator-wire';
import { HistoryWalk } from './history-walk';
import { type PublishFailure, publishFailure } from './publish-failure';
import { fieldText, SETTINGS_GROUP, type SettingsGroup } from './settings-group';

export type ScreenState =
  | { readonly status: 'loading' }
  | { readonly status: 'ready' }
  | { readonly status: 'failed'; readonly error: ApiError };

export type Notice =
  | {
      readonly kind: 'published';
      readonly revision: number;
      readonly values: Readonly<Record<string, unknown>>;
    }
  | { readonly kind: 'copied'; readonly revision: number }
  | { readonly kind: 'used-current' }
  | { readonly kind: 'kept' };

interface SettingsState {
  readonly screen: ScreenState;
  readonly current: CurrentSettings | null;
  readonly draft: Readonly<Record<string, string>>;
  /** A newer revision refused a publish; the comparison stays until a choice or a new publish. */
  readonly conflict: boolean;
  /** Typed values the server has not been seen to hold; a read must not replace them. */
  readonly draftOwed: boolean;
  readonly notice: Notice | null;
  readonly failure: PublishFailure | null;
  readonly publishing: boolean;
}

const INITIAL: SettingsState = {
  screen: { status: 'loading' },
  current: null,
  draft: {},
  conflict: false,
  draftOwed: false,
  notice: null,
  failure: null,
  publishing: false,
};

function textOf(
  group: SettingsGroup,
  values: Readonly<Record<string, unknown>>,
): Readonly<Record<string, string>> {
  return Object.fromEntries(
    group.fields.map((field) => [field.name, fieldText(values[field.name])]),
  );
}

/** Whether the form holds something other than the revision it was read from. */
function differs(
  group: SettingsGroup,
  current: CurrentSettings | null,
  draft: Readonly<Record<string, string>>,
): boolean {
  const values = current?.view.fields;
  return group.fields.some((field) => draft[field.name] !== fieldText(values?.[field.name]));
}

export const SettingsStore = signalStore(
  withState(INITIAL),
  withProps(() => {
    const api = inject(OperatorApi);
    const group = inject(SETTINGS_GROUP);
    return {
      _api: api,
      group,
      history: new HistoryWalk((cursor) => api.readHistory(group.id, cursor)),
    };
  }),
  withComputed((store) => ({
    /** After dropping the draft, publishing waits for a new value. */
    blocked: computed(() => {
      if (store.notice()?.kind !== 'used-current') return false;
      return !differs(store.group, store.current(), store.draft());
    }),
  })),
  withMethods((store) => ({
    async _read(keepDraft: boolean): Promise<void> {
      try {
        const [current, page] = await Promise.all([
          store._api.readSettings(store.group.id),
          store._api.readHistory(store.group.id, null),
        ]);
        store.history.adopt(page);
        patchState(store, {
          current,
          screen: { status: 'ready' },
          draftOwed: false,
          ...(keepDraft ? {} : { draft: textOf(store.group, current.view.fields) }),
        });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        patchState(store, { screen: { status: 'failed', error: failure.error } });
      }
    },
  })),
  withMethods((store) => ({
    async load(): Promise<void> {
      patchState(store, { screen: { status: 'loading' } });
      // A comparison or an unanswered publish still owed keeps the typed values.
      await store._read(store.conflict() || store.draftOwed());
    },
    /**
     * After an unanswered publish: the server's values again. Typed values stay, but an untouched
     * form takes the new ones, or publishing it would put old values over a newer revision.
     */
    async reread(): Promise<void> {
      const draftOwed = differs(store.group, store.current(), store.draft());
      patchState(store, { failure: null, draftOwed });
      await store._read(draftOwed);
    },
    edit(name: string, value: string): void {
      patchState(store, { draft: { ...store.draft(), [name]: value }, failure: null });
    },
    clearFailure(): void {
      patchState(store, { failure: null });
    },
    useCurrent(): void {
      const current = store.current();
      if (current === null) return;
      const draft = textOf(store.group, current.view.fields);
      patchState(store, { draft, conflict: false, notice: { kind: 'used-current' } });
    },
    keepMine(): void {
      patchState(store, { conflict: false, notice: { kind: 'kept' } });
    },
    /** Client only: publishing them later quotes the current revision like any other change. */
    copy(revision: SettingsHistoryItem): void {
      patchState(store, {
        draft: textOf(store.group, revision.after),
        failure: null,
        notice: { kind: 'copied', revision: revision.seq },
      });
    },
  })),
  withMethods((store) => ({
    async _refused(error: ApiError): Promise<void> {
      switch (error.kind) {
        case 'unauthenticated':
          return;
        case 'precondition_failed':
          // Nothing is compared or sent until the newer values are here: the held ones are stale.
          patchState(store, { conflict: true, screen: { status: 'loading' } });
          await store._read(true);
          return;
        case 'forbidden':
          patchState(store, { screen: { status: 'failed', error } });
          return;
      }
      patchState(store, { failure: publishFailure(error, store.group) });
    },
  })),
  withMethods((store) => ({
    async publish(): Promise<void> {
      const current = store.current();
      const usable = store.screen().status === 'ready' && !store.blocked() && !store.publishing();
      if (current === null || !usable) return;
      const draft = store.draft();
      const fields = Object.fromEntries(
        store.group.fields.map((field) => [field.name, Number(draft[field.name])]),
      );
      patchState(store, { publishing: true, conflict: false, failure: null, notice: null });
      try {
        const published = await store._api.publish(store.group.id, fields, current.etag);
        const { view } = published;
        patchState(store, {
          current: published,
          // Values copied in while the answer was awaited are still the operator's.
          ...(store.draft() === draft ? { draft: textOf(store.group, view.fields) } : {}),
          notice: { kind: 'published', revision: view.revision.seq, values: view.fields },
        });
        await store.history.reload();
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        await store._refused(failure.error);
      } finally {
        patchState(store, { publishing: false });
      }
    },
  })),
);

export type SettingsStore = InstanceType<typeof SettingsStore>;
