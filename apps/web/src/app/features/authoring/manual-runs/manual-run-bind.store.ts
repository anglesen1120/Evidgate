// The release id typed into the bind dialog and the read that checks it before anything is sent.
// The bind itself belongs to the run store, which keeps its key and the header.
import { inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { isUuid, REF_IDLE, releaseCheckOf, type RefCheck } from './manual-run.model';

interface BindState {
  readonly releaseId: string;
  readonly check: RefCheck;
  /** The typed id is not a UUID; nothing was read. */
  readonly malformed: boolean;
}

export const ManualRunBindStore = signalStore(
  withState<BindState>({ releaseId: '', check: REF_IDLE, malformed: false }),
  withProps(() => ({
    releases: inject(ReleasesDataService),
    /** Every newer id or check supersedes the answer still on the way. */
    reads: { sequence: 0 },
  })),
  withMethods((store) => ({
    setReleaseId(releaseId: string): void {
      store.reads.sequence += 1;
      patchState(store, { releaseId, check: REF_IDLE, malformed: false });
    },

    async verify(): Promise<void> {
      const id = store.releaseId().trim();
      const read = ++store.reads.sequence;
      if (id === '' || !isUuid(id)) {
        patchState(store, { check: REF_IDLE, malformed: id !== '' });
        return;
      }
      patchState(store, { check: { kind: 'checking' }, malformed: false });
      try {
        const release = await store.releases.get(id);
        if (read !== store.reads.sequence) return;
        patchState(store, {
          check: releaseCheckOf({ name: release.name, state: release.state }, null),
        });
      } catch (error) {
        if (read !== store.reads.sequence) return;
        if (!isApiRequestError(error)) throw error;
        patchState(store, { check: releaseCheckOf(null, error.error) });
      }
    },
  })),
  withHooks((store) => ({
    onDestroy: () => {
      store.reads.sequence += 1;
    },
  })),
);
