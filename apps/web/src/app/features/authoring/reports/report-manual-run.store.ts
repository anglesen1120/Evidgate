import { inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { isUuid } from '../manual-runs/manual-run.model';

/** `none`: no run was asked for, so the report takes its scope from the picker. */
export type ReportRunStatus =
  'none' | 'loading' | 'ready' | 'open' | 'invalid' | 'not_found' | 'unreadable' | 'failed';

interface ReportRunState {
  readonly status: ReportRunStatus;
  readonly runId: string | null;
  readonly name: string;
}

const NO_RUN: ReportRunState = { status: 'none', runId: null, name: '' };

const refusedStatus = (error: ApiError): ReportRunStatus => {
  if (error.kind === 'not_found') return 'not_found';
  return error.kind === 'forbidden' ? 'unreadable' : 'failed';
};

/** The one closed manual run a report was started for; only a `ready` run may be sent. */
export const ReportManualRunStore = signalStore(
  withState(NO_RUN),
  withProps(() => ({
    _data: inject(ManualRunsDataService),
    _io: { abort: new AbortController() },
  })),
  withMethods((store) => {
    const restart = (next: ReportRunState): AbortSignal => {
      store._io.abort.abort();
      store._io.abort = new AbortController();
      patchState(store, next);
      return store._io.abort.signal;
    };
    return {
      async read(projectId: string, runId: string): Promise<void> {
        if (!isUuid(runId)) {
          restart({ status: 'invalid', runId: null, name: '' });
          return;
        }
        const signal = restart({ status: 'loading', runId, name: '' });
        try {
          const run = await store._data.get(runId, { limit: 1 }, signal);
          if (signal.aborted) return;
          // The run route is not scoped by project; a report takes runs of its own project only.
          if (run.project_id !== projectId) patchState(store, { status: 'not_found' });
          else {
            const status = run.state === 'closed' ? 'ready' : 'open';
            patchState(store, { status, name: run.name });
          }
        } catch (error) {
          if (signal.aborted) return;
          if (!isApiRequestError(error)) throw error;
          patchState(store, { status: refusedStatus(error.error) });
        }
      },
      clear(): void {
        restart(NO_RUN);
      },
    };
  }),
  withHooks({ onDestroy: (store) => store._io.abort.abort() }),
);
