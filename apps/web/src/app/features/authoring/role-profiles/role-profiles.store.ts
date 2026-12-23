import { computed, effect, inject, resource } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RoleProfileCloneSeed, RolePromptTemplate } from '@evidgate/sdk';

import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AI_WRITE } from '../ai-settings/ai-settings.model';
import { createCursorPages } from './cursor-pages';
import { profileScope } from './role-profile-scope';

export const RoleProfilesStore = signalStore(
  withState({
    cloning: '',
    failure: null as ApiError | null,
    failedSeed: null as RolePromptTemplate | null,
  }),
  withProps(() => ({
    data: inject(RoleProfilesDataService),
    session: inject(SessionStore),
    viewport: inject(NarrowMutationPolicy),
    retryWait: createRetryAfterWait(),
    intent: new KeyedIntent(),
  })),
  withProps((store) => ({ scope: profileScope(store.session) })),
  withProps((store) => ({
    profiles: createCursorPages({
      scope: store.scope,
      load: (scope, cursor, size, signal) => store.data.list(scope.project, cursor, signal, size),
    }),
    // The catalogue belongs to the platform; the scope only gates the read and resets it.
    seeds: resource({
      params: () => store.scope(),
      loader: ({ abortSignal }) => store.data.seeds(null, abortSignal),
    }),
  })),
  withComputed((store) => ({
    canWrite: computed(() => !!store.scope() && store.session.has(AI_WRITE)),
    seedError: computed(() => {
      const failure = store.seeds.error();
      return isApiRequestError(failure) ? failure.error : null;
    }),
  })),
  withMethods((store) => ({
    /** Copies one seed into a new custom profile; returns its id once the server has it. */
    async clone(seed: RolePromptTemplate): Promise<string | null> {
      const scope = store.scope();
      if (
        !scope ||
        !store.canWrite() ||
        !store.viewport.allowsMutation() ||
        store.cloning() !== '' ||
        !store.retryWait.ready()
      )
        return null;
      const clone_seed: RoleProfileCloneSeed = { id: seed.id, seed_version: seed.seed_version };
      const body = { clone_seed };
      const key = store.intent.keyFor({ project: scope.project, body });
      patchState(store, { cloning: seed.id, failure: null, failedSeed: null });
      try {
        const receipt = await store.data.create(scope.project, body, key);
        store.intent.settle(null);
        return store.scope() === scope ? receipt.id : null;
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        store.intent.settle(error.error);
        if (store.scope() === scope) {
          patchState(store, { failure: error.error, failedSeed: seed });
          store.retryWait.start(error.error.retryAfterSeconds);
        }
        return null;
      } finally {
        patchState(store, { cloning: '' });
      }
    },
  })),
  withHooks((store) => {
    return {
      onInit() {
        let previous = store.scope();
        effect(() => {
          const current = store.scope();
          if (current === previous) return;
          previous = current;
          store.intent.settle(null);
          store.retryWait.clear();
          patchState(store, { failure: null, failedSeed: null });
        });
      },
      onDestroy() {
        store.retryWait.clear();
      },
    };
  }),
);
