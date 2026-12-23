// One settings group on screen: what the server holds, what has been typed, and what the last
// publish did. Component-scoped, so leaving the screen or losing the session drops all of it. A
// secret is never part of it: `publish` takes the typed values and passes them on.

import {
  computed,
  createEnvironmentInjector,
  DestroyRef,
  EnvironmentInjector,
  inject,
} from '@angular/core';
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
import { type PublishFailure, publishFailure, sessionUnchecked } from './publish-failure';
import {
  draftValue,
  inForce,
  sentValue,
  SETTINGS_GROUP,
  type SettingsGroup,
} from './settings-group';

export type ScreenState =
  | { readonly status: 'loading' }
  | { readonly status: 'ready' }
  | { readonly status: 'failed'; readonly error: ApiError };

/** How the comparison was reached: a publish the server refused, or one it never answered. */
export type Conflict = 'refused' | 'unanswered';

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
  /** A newer revision under typed values; the comparison stays until a choice or a new publish. */
  readonly conflict: Conflict | null;
  /** Typed values the server has not been seen to hold; a read must not replace them. */
  readonly draftOwed: boolean;
  readonly notice: Notice | null;
  readonly failure: PublishFailure | null;
  readonly publishing: boolean;
  /** Slots with something typed into them now; never what was typed. */
  readonly typedSlots: readonly string[];
  /**
   * Slots whose typed value was taken for an attempt that has not succeeded, so it has to be typed
   * again. Held here because a conflict rebuilds the form.
   */
  readonly droppedSlots: readonly string[];
  /** The server wants a newer sign-in before it takes this change. */
  readonly reauth: boolean;
}

const INITIAL: SettingsState = {
  screen: { status: 'loading' },
  current: null,
  draft: {},
  conflict: null,
  draftOwed: false,
  notice: null,
  failure: null,
  publishing: false,
  typedSlots: [],
  droppedSlots: [],
  reauth: false,
};

function textOf(
  group: SettingsGroup,
  value: (name: string) => unknown,
): Readonly<Record<string, string>> {
  return Object.fromEntries(
    group.fields.map((field) => [field.name, draftValue(field, value(field.name))]),
  );
}

function draftOf(group: SettingsGroup, current: CurrentSettings): Readonly<Record<string, string>> {
  return textOf(group, (name) => inForce(current.view, name));
}

/** Whether the form holds something other than the values it was read from. */
function differs(
  group: SettingsGroup,
  current: CurrentSettings | null,
  draft: Readonly<Record<string, string>>,
): boolean {
  return group.fields.some(
    (field) => draft[field.name] !== draftValue(field, inForce(current?.view, field.name)),
  );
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
      if (store.notice()?.kind !== 'used-current' || store.typedSlots().length > 0) return false;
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
        // A kept draft was typed over the revision held until now. Over a newer one it is compared
        // first, or publishing would put the fields left alone back to their old values unnoticed.
        const superseded =
          keepDraft &&
          current.etag !== store.current()?.etag &&
          differs(store.group, current, store.draft());
        patchState(store, {
          current,
          screen: { status: 'ready' },
          draftOwed: false,
          ...(keepDraft ? {} : { draft: draftOf(store.group, current) }),
          // A refusal already known stays the reason.
          ...(superseded && store.conflict() === null ? { conflict: 'unanswered' } : {}),
        });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        patchState(store, { screen: { status: 'failed', error: failure.error } });
      }
    },
  })),
  withMethods((store) => ({
    async load(): Promise<void> {
      // The form is rebuilt, so no secret field holds anything.
      patchState(store, { screen: { status: 'loading' }, typedSlots: [], droppedSlots: [] });
      // A comparison or an unanswered publish still owed keeps the typed values.
      await store._read(store.conflict() !== null || store.draftOwed());
    },
    /**
     * After an unanswered publish: the server's values again. An untouched form takes the new ones;
     * typed values stay, with the comparison when the revision moved under them.
     */
    async reread(): Promise<void> {
      const draftOwed = differs(store.group, store.current(), store.draft());
      patchState(store, { failure: null, draftOwed });
      await store._read(draftOwed);
    },
    edit(name: string, value: string): void {
      patchState(store, { draft: { ...store.draft(), [name]: value }, failure: null });
    },
    /** Records that a secret field has or lost content, never the content. */
    noteTyped(slot: string, typed: boolean): void {
      const others = store.typedSlots().filter((name) => name !== slot);
      patchState(store, {
        typedSlots: typed ? [...others, slot] : others,
        ...(typed
          ? { failure: null, droppedSlots: store.droppedSlots().filter((name) => name !== slot) }
          : {}),
      });
    },
    /** The slots whose value a submit attempt has just emptied from the form. */
    noteTaken(slots: readonly string[]): void {
      patchState(store, { droppedSlots: slots });
    },
    /** The slot's typed value was thrown away with no attempt having taken it. */
    noteDiscarded(slot: string): void {
      patchState(store, { droppedSlots: [...store.droppedSlots(), slot] });
    },
    clearFailure(): void {
      patchState(store, { failure: null });
    },
    closeReauth(): void {
      patchState(store, { reauth: false });
    },
    /**
     * Asked before consent to write a secret: a sign-in the server would refuse opens the re-sign-in
     * request instead. `false` means nothing may be sent.
     */
    async confirmRecentSignIn(): Promise<boolean> {
      try {
        const { signedInRecently } = await store._api.readSession();
        if (!signedInRecently) patchState(store, { reauth: true });
        return signedInRecently;
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        // A lost session has already left the screen.
        if (failure.error.kind !== 'unauthenticated') {
          patchState(store, { failure: sessionUnchecked(failure.error) });
        }
        return false;
      }
    },
    useCurrent(): void {
      const current = store.current();
      if (current === null) return;
      const draft = draftOf(store.group, current);
      patchState(store, { draft, conflict: null, notice: { kind: 'used-current' } });
    },
    keepMine(): void {
      patchState(store, { conflict: null, notice: { kind: 'kept' } });
    },
    /** Client only: publishing them later quotes the current revision like any other change. */
    copy(revision: SettingsHistoryItem): void {
      patchState(store, {
        draft: textOf(store.group, (name) => revision.after[name]),
        failure: null,
        notice: { kind: 'copied', revision: revision.seq },
      });
    },
  })),
  withMethods((store) => ({
    async _refused(error: ApiError): Promise<void> {
      if (error.code === 'sign_in_required') {
        patchState(store, { reauth: true });
        return;
      }
      switch (error.kind) {
        case 'unauthenticated':
          return;
        case 'precondition_failed':
          // Nothing is compared or sent until the newer values are here: the held ones are stale.
          patchState(store, { conflict: 'refused', screen: { status: 'loading' } });
          await store._read(true);
          return;
        case 'forbidden':
          // Refusing to raise a ceiling refuses that one change, not the screen.
          if (error.code === 'billing_write_required') break;
          patchState(store, { screen: { status: 'failed', error } });
          return;
      }
      patchState(store, { failure: publishFailure(error, store.group) });
    },
  })),
  withMethods((store) => ({
    /** `secrets` holds only the slots being written; the caller empties its fields first. */
    async publish(secrets: Readonly<Record<string, string>> = {}): Promise<void> {
      const current = store.current();
      const usable = store.screen().status === 'ready' && !store.publishing();
      const written = Object.keys(secrets).length > 0;
      if (current === null || !usable || (store.blocked() && !written)) return;
      const draft = store.draft();
      const fields = Object.fromEntries(
        store.group.fields.map((field) => [
          field.name,
          sentValue(field, draft[field.name] ?? '', current.view.fields[field.name]),
        ]),
      );
      patchState(store, { publishing: true, conflict: null, failure: null, notice: null });
      try {
        const published = store.group.write
          ? await store.group.write(store._api, fields, current.etag)
          : await store._api.publish(
              store.group.id,
              fields,
              current.etag,
              written ? secrets : undefined,
            );
        const { view } = published;
        const values = Object.fromEntries(
          store.group.fields.map((field) => [field.name, inForce(view, field.name)]),
        );
        patchState(store, {
          current: published,
          // Values copied in while the answer was awaited are still the operator's.
          ...(store.draft() === draft ? { draft: draftOf(store.group, published) } : {}),
          notice: { kind: 'published', revision: view.revision.seq, values },
          droppedSlots: [],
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

/** A store for one group, for a screen that shows several; call in an injection context. */
export function createSettingsStore(group: SettingsGroup): SettingsStore {
  const injector = createEnvironmentInjector(
    [SettingsStore, { provide: SETTINGS_GROUP, useValue: group }],
    inject(EnvironmentInjector),
  );
  inject(DestroyRef).onDestroy(() => injector.destroy());
  return injector.get(SettingsStore);
}
