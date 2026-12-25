import { computed, inject } from '@angular/core';
import { patchState, signalStore, withComputed, withMethods, withState } from '@ngrx/signals';
import type { ReleaseDecision, ReleaseDetail } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { releaseViewOf, type ReleaseView } from './release-model';

export type RegionStatus = 'idle' | 'loading' | 'ready' | 'error' | 'not-found' | 'forbidden';

interface ReleaseViewState {
  releaseId: string | null;
  release: ReleaseDetail | null;
  releaseStatus: RegionStatus;
  releaseError: ApiError | null;
  decision: ReleaseDecision | null;
  decisionStatus: RegionStatus;
  decisionError: ApiError | null;
}

const INITIAL_STATE: ReleaseViewState = {
  releaseId: null,
  release: null,
  releaseStatus: 'idle',
  releaseError: null,
  decision: null,
  decisionStatus: 'idle',
  decisionError: null,
};

/** A rejection that is not the server's answer: no response exists, so nothing is taken from it. */
const UNRESOLVED_FAILURE: ApiError = {
  kind: 'unexpected',
  status: 0,
  code: 'request_unresolved',
  message: 'The request did not complete, so nothing was confirmed. Try again.',
  requestId: null,
  retryable: true,
  details: [],
  retryAfterSeconds: null,
};

/** 404 and 403 have their own screens; every other refusal is retryable-or-stated error copy. */
function statusFor(error: ApiError): RegionStatus {
  if (error.kind === 'not_found') return 'not-found';
  return error.kind === 'forbidden' ? 'forbidden' : 'error';
}

export const ReleaseViewStore = signalStore(
  withState<ReleaseViewState>(INITIAL_STATE),
  withComputed(({ release, decision, releaseStatus }) => ({
    view: computed<ReleaseView | null>(() => {
      const loaded = release();
      return loaded === null || releaseStatus() !== 'ready'
        ? null
        : releaseViewOf(loaded, decision());
    }),
  })),
  withMethods((store) => {
    const data = inject(ReleasesDataService);
    let currentId: string | null = null;
    let releaseRead = 0;
    let decisionRead = 0;

    async function readRelease(releaseId: string, read: number): Promise<void> {
      try {
        const release = await data.get(releaseId);
        if (currentId !== releaseId || read !== releaseRead) return;
        patchState(store, { release, releaseStatus: 'ready', releaseError: null });
      } catch (error: unknown) {
        if (currentId !== releaseId || read !== releaseRead) return;
        const failure = isApiRequestError(error) ? error.error : UNRESOLVED_FAILURE;
        patchState(store, {
          release: null,
          releaseStatus: statusFor(failure),
          releaseError: failure,
        });
      }
    }

    async function readDecision(releaseId: string, read: number): Promise<void> {
      try {
        const decision = await data.decision(releaseId);
        if (currentId !== releaseId || read !== decisionRead) return;
        patchState(store, { decision, decisionStatus: 'ready', decisionError: null });
      } catch (error: unknown) {
        if (currentId !== releaseId || read !== decisionRead) return;
        const failure = isApiRequestError(error) ? error.error : UNRESOLVED_FAILURE;
        patchState(store, {
          decision: null,
          decisionStatus: statusFor(failure),
          decisionError: failure,
        });
      }
    }

    return {
      /**
       * Read the release and its decision as two independent regions: one failing or being
       * forbidden never hides the other. Both start together; a previous id's answer is dropped.
       */
      async load(releaseId: string): Promise<void> {
        currentId = releaseId;
        patchState(store, {
          ...INITIAL_STATE,
          releaseId,
          releaseStatus: 'loading',
          decisionStatus: 'loading',
        });
        await Promise.all([
          readRelease(releaseId, ++releaseRead),
          readDecision(releaseId, ++decisionRead),
        ]);
      },
      async retryRelease(): Promise<void> {
        const releaseId = currentId;
        if (releaseId === null) return;
        patchState(store, { release: null, releaseStatus: 'loading', releaseError: null });
        await readRelease(releaseId, ++releaseRead);
      },
      async retryDecision(): Promise<void> {
        const releaseId = currentId;
        if (releaseId === null) return;
        patchState(store, { decision: null, decisionStatus: 'loading', decisionError: null });
        await readDecision(releaseId, ++decisionRead);
      },
    };
  }),
);
