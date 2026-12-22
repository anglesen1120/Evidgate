// The share links of one report. The token of a new link passes straight to the caller: it is
// never kept in this state.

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
import type { TestReportShareCreatedDto, TestReportShareDto } from '@evidgate/sdk';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { withReportPages } from './report-pages.feature';
import { REPORT_SHARE_COPY } from './report-share.copy';

interface ShareWriteState {
  readonly creating: boolean;
  readonly createError: ApiError | null;
  readonly revoking: boolean;
  readonly revokeError: ApiError | null;
}

const IDLE: ShareWriteState = {
  creating: false,
  createError: null,
  revoking: false,
  revokeError: null,
};

/** No answer says whether the server acted, so a create may have issued a link. */
export function createOutcomeUnknown(error: ApiError): boolean {
  return error.kind === 'network' || error.kind === 'timeout' || error.kind === 'unexpected';
}

export const ReportShareStore = signalStore(
  withReportPages<TestReportShareDto>((row) => row.share_id, REPORT_SHARE_COPY),
  withState<ShareWriteState>(IDLE),
  withProps(() => ({
    _data: inject(ReportsDataService),
    _createWait: createRetryAfterWait(),
    _revokeWait: createRetryAfterWait(),
    _subject: { projectId: '', reportId: '' },
    _writes: new AbortController(),
  })),
  withComputed((store) => ({
    createReady: computed(() => store._createWait.ready()),
    revokeReady: computed(() => store._revokeWait.ready()),
  })),
  withMethods((store) => ({
    async open(projectId: string, reportId: string): Promise<void> {
      Object.assign(store._subject, { projectId, reportId });
      await store.openPages({
        key: `${projectId}/${reportId}`,
        read: (query, signal) => store._data.listShares(projectId, reportId, query, signal),
      });
    },
    /** Issues one link; `null` when nothing was issued or the answer no longer matters. */
    async create(expiresInDays: number): Promise<TestReportShareCreatedDto | null> {
      if (store.creating() || !store._createWait.ready()) return null;
      const { projectId, reportId } = store._subject;
      const { signal } = store._writes;
      patchState(store, { creating: true, createError: null });
      try {
        const created = await store._data.createShare(
          projectId,
          reportId,
          { expires_in_days: expiresInDays },
          signal,
        );
        if (signal.aborted) return null;
        void store.reload();
        return created;
      } catch (error) {
        if (signal.aborted) return null;
        if (!isApiRequestError(error)) throw error;
        store._createWait.start(error.error.retryAfterSeconds);
        patchState(store, { createError: error.error });
        // The link may exist: the list is the only place the author can find out.
        if (createOutcomeUnknown(error.error)) void store.reload();
        return null;
      } finally {
        if (!signal.aborted) patchState(store, { creating: false });
      }
    },
    /** Revokes one link and re-reads the page; `false` when it is still active. */
    async revoke(shareId: string): Promise<boolean> {
      if (store.revoking() || !store._revokeWait.ready()) return false;
      const { projectId, reportId } = store._subject;
      const { signal } = store._writes;
      patchState(store, { revoking: true, revokeError: null });
      try {
        await store._data.revokeShare(projectId, reportId, shareId, signal);
        if (signal.aborted) return false;
        await store.reloadCurrent();
        return true;
      } catch (error) {
        if (signal.aborted) return false;
        if (!isApiRequestError(error)) throw error;
        store._revokeWait.start(error.error.retryAfterSeconds);
        patchState(store, { revokeError: error.error });
        // Someone else removed the link or the report: the row on screen is stale.
        if (error.error.kind === 'not_found') void store.reloadCurrent();
        return false;
      } finally {
        if (!signal.aborted) patchState(store, { revoking: false });
      }
    },
    resetCreate(): void {
      patchState(store, { createError: null });
    },
    resetRevoke(): void {
      patchState(store, { revokeError: null });
    },
  })),
  withHooks({
    onDestroy: (store) => {
      store._writes.abort();
      store._createWait.clear();
      store._revokeWait.clear();
    },
  }),
);
