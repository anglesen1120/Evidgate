import { Location } from '@angular/common';
import { computed, effect, inject, linkedSignal, resource, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RoleProfile, RoleProfileDocument } from '@evidgate/sdk';
import { map } from 'rxjs';

import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AI_WRITE, normalized } from '../ai-settings/ai-settings.model';
import { openedScope, profileScope } from './role-profile-scope';
import {
  contentOf,
  draftOf,
  EMPTY_DRAFT,
  sameDraft,
  type ProfileDraft,
} from './role-profiles.model';

export type ProfileOutcome = '' | 'created' | 'saved' | 'unchanged' | 'retired' | 'reactivated';

interface EditorState {
  readonly saving: boolean;
  readonly failure: ApiError | null;
  readonly conflictOpen: boolean;
  readonly outcome: ProfileOutcome;
  /** The version the last accepted write produced; ahead of the head until it is read again. */
  readonly savedVersion: number;
  readonly createdId: string;
  readonly restoring: boolean;
  /** The session could not be moved back to the opened project. */
  readonly scopeLost: boolean;
}

const IDLE: Omit<EditorState, 'saving'> = {
  failure: null,
  conflictOpen: false,
  outcome: '',
  savedVersion: 0,
  createdId: '',
  restoring: false,
  scopeLost: false,
};

function apiError(failure: unknown): ApiError | null {
  return isApiRequestError(failure) ? failure.error : null;
}

export const RoleProfileEditorStore = signalStore(
  withState<EditorState>({ saving: false, ...IDLE }),
  withProps(() => ({
    data: inject(RoleProfilesDataService),
    route: inject(ActivatedRoute),
    session: inject(SessionStore),
    viewport: inject(NarrowMutationPolicy),
    location: inject(Location),
    retryWait: createRetryAfterWait(),
    intent: new KeyedIntent(),
  })),
  withProps((store) => ({
    published: profileScope(store.session),
    /** Empty on the route that creates a profile. */
    profileId: toSignal(store.route.paramMap.pipe(map((params) => params.get('profileId') ?? '')), {
      requireSync: true,
    }),
    address: toSignal(
      store.route.paramMap.pipe(
        map((params) =>
          ['orgId', 'projectId', 'profileId'].map((key) => params.get(key) ?? '').join('/'),
        ),
      ),
      { requireSync: true },
    ),
  })),
  withProps((store) => ({ scope: openedScope(store.published, store.address, store.session) })),
  withProps((store) => ({
    /** Whether the session still publishes the project this editor was opened in. */
    here: computed(() => {
      const opened = store.scope();
      const now = store.published();
      return !!opened && now?.org === opened.org && now.project === opened.project;
    }),
  })),
  withProps((store) => ({
    /** The project and profile on screen; a write answering for another one is dropped. */
    visit: computed(() => `${store.scope()?.project ?? ''}:${store.profileId()}`),
  })),
  withProps((store) => ({
    head: resource({
      params: () => {
        const scope = store.scope();
        const id = store.profileId();
        return scope && id ? { scope, id } : undefined;
      },
      loader: ({ params, abortSignal }) =>
        store.data.read(params.scope.project, params.id, undefined, abortSignal),
    }),
  })),
  withProps((store) => ({
    base: linkedSignal<
      { key: string; loaded: RoleProfile | undefined; failure: ApiError | null },
      RoleProfile | undefined
    >({
      source: () => ({
        key: store.visit(),
        loaded: store.head.hasValue() ? store.head.value() : undefined,
        failure: apiError(store.head.error()),
      }),
      computation: (now, previous) => {
        if (now.loaded) return now.loaded;
        const kind = now.failure?.kind;
        if (kind === 'forbidden' || kind === 'not_found' || kind === 'unauthenticated')
          return undefined;
        return previous && previous.source.key === now.key ? previous.value : undefined;
      },
    }),
    conflict: resource({
      params: () => {
        const scope = store.scope();
        const id = store.profileId();
        return store.conflictOpen() && scope && id ? { scope, id } : undefined;
      },
      loader: ({ params, abortSignal }) =>
        store.data.read(params.scope.project, params.id, undefined, abortSignal),
    }),
  })),
  withProps((store) => {
    // A refreshed read of the same version must not overwrite what is being typed.
    const version = computed(() => `${store.visit()}:${store.base()?.version_no ?? 0}`);
    return {
      draft: linkedSignal({
        source: version,
        computation: (): ProfileDraft => {
          const base = untracked(store.base);
          return base ? draftOf(base.content) : EMPTY_DRAFT;
        },
      }),
      reason: linkedSignal({ source: version, computation: () => '' }),
    };
  }),
  withComputed((store) => {
    const outdated = computed(() => store.savedVersion() > (store.base()?.version_no ?? Infinity));
    const contentDirty = computed(() => {
      if (store.createdId() !== '' || outdated()) return false;
      if (store.profileId() === '') return !sameDraft(store.draft(), EMPTY_DRAFT);
      const base = store.base();
      return !!base && !sameDraft(store.draft(), draftOf(base.content));
    });
    return {
      unrestored: computed(() => store.scopeLost() && !store.here()),
      outdated,
      contentDirty,
      dirty: computed(
        () => contentDirty() || (store.createdId() === '' && !outdated() && store.reason() !== ''),
      ),
      // Elsewhere the session's grants belong to another project: the last answer holds.
      canWrite: linkedSignal<{ open: boolean; here: boolean; write: boolean }, boolean>({
        source: () => ({
          open: !!store.scope(),
          here: store.here(),
          write: store.session.has(AI_WRITE),
        }),
        computation: (now, previous) =>
          now.open && (now.here ? now.write : (previous?.value ?? false)),
      }),
      error: computed(() => apiError(store.head.error())),
      conflictError: computed(() => apiError(store.conflict.error())),
    };
  }),
  withMethods((store) => {
    /** `true` when a write may start now; every handler re-checks the live viewport. */
    function ready(): boolean {
      return (
        store.here() &&
        store.canWrite() &&
        store.viewport.allowsMutation() &&
        store.retryWait.ready() &&
        !store.saving() &&
        !store.outdated()
      );
    }

    function settleFailure(error: unknown, visit: string): void {
      if (!isApiRequestError(error)) throw error;
      store.intent.settle(error.error);
      if (store.visit() !== visit) return;
      patchState(store, {
        failure: error.error,
        conflictOpen: error.error.kind === 'precondition_failed',
      });
      store.retryWait.start(error.error.retryAfterSeconds);
    }

    /** Appends a version on top of the head the draft was based on. */
    async function write(
      content: RoleProfileDocument,
      retired: boolean,
      outcome: ProfileOutcome,
    ): Promise<void> {
      const scope = store.scope();
      const base = store.base();
      const id = store.profileId();
      if (!scope || !base || !ready()) return;
      const reason = normalized(store.reason());
      const body = { content, retired, ...(reason ? { reason } : {}) };
      const key = store.intent.keyFor({ project: scope.project, id, base: base.version_no, body });
      const visit = store.visit();
      patchState(store, { saving: true, failure: null, outcome: '' });
      try {
        const written = await store.data.save(scope.project, id, body, base.version_no, key);
        store.intent.settle(null);
        if (store.visit() !== visit) return;
        patchState(store, {
          outcome: written.appended ? outcome : 'unchanged',
          savedVersion: written.receipt.version_no,
        });
        if (written.appended) {
          // The receipt carries no content: the new head is shown only once it has been read.
          store.head.reload();
        } else {
          store.draft.set(draftOf(base.content));
          store.reason.set('');
        }
      } catch (error) {
        settleFailure(error, visit);
      } finally {
        patchState(store, { saving: false });
      }
    }

    async function create(content: RoleProfileDocument): Promise<void> {
      const scope = store.scope();
      if (!scope || store.createdId() !== '' || !ready()) return;
      const reason = normalized(store.reason());
      const body = { content, ...(reason ? { reason } : {}) };
      const key = store.intent.keyFor({ project: scope.project, body });
      const visit = store.visit();
      patchState(store, { saving: true, failure: null, outcome: '' });
      try {
        const receipt = await store.data.create(scope.project, body, key);
        store.intent.settle(null);
        if (store.visit() === visit) patchState(store, { createdId: receipt.id });
      } catch (error) {
        settleFailure(error, visit);
      } finally {
        patchState(store, { saving: false });
      }
    }

    return {
      /** Creates the profile, or saves a new version. */
      async save(): Promise<void> {
        const content = contentOf(store.draft());
        if (!content) return;
        if (store.profileId() === '') await create(content);
        else await write(content, store.base()?.retired ?? false, 'saved');
      },
      /** Retiring and reactivating keep the stored content; an edited draft is saved first. */
      async setRetired(retired: boolean): Promise<void> {
        const base = store.base();
        if (!base || store.contentDirty()) return;
        await write(base.content, retired, retired ? 'retired' : 'reactivated');
      },
      edit(patch: Partial<ProfileDraft>): void {
        store.draft.update((draft) => ({ ...draft, ...patch }));
        if (store.retryWait.ready()) patchState(store, { failure: null, outcome: '' });
      },
      editReason(reason: string): void {
        store.reason.set(reason);
        if (store.retryWait.ready()) patchState(store, { failure: null, outcome: '' });
      },
      /** The destination's guards have already moved the session; staying has to move it back. */
      async restoreScope(): Promise<void> {
        const opened = store.scope();
        if (!opened) return;
        if (store.here()) return patchState(store, { scopeLost: false });
        patchState(store, { restoring: true });
        try {
          const answer = await store.session.resolveScope(opened.org, opened.project);
          // A newer navigation owns the scope then, and asks about the draft itself.
          if (answer !== 'superseded') patchState(store, { scopeLost: !store.here() });
        } finally {
          patchState(store, { restoring: false });
        }
      },
      /** The explicit reload of a conflict: the current head replaces the draft. */
      reloadConflict(): void {
        if (!store.conflict.hasValue()) {
          store.conflict.reload();
          return;
        }
        store.head.set(store.conflict.value());
        patchState(store, { conflictOpen: false, failure: null, savedVersion: 0 });
      },
      openConflict(): void {
        patchState(store, { conflictOpen: true });
      },
      closeConflict(): void {
        patchState(store, { conflictOpen: false });
      },
    };
  }),
  withHooks((store) => ({
    onInit() {
      const state: unknown = store.location.getState();
      if (typeof state === 'object' && state && 'created' in state && state.created === true)
        patchState(store, { outcome: 'created' });
      let previous = store.visit();
      effect(() => {
        const current = store.visit();
        if (current === previous) return;
        previous = current;
        store.intent.settle(null);
        store.retryWait.clear();
        patchState(store, IDLE);
      });
    },
    onDestroy() {
      store.retryWait.clear();
    },
  })),
);
