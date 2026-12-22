import { DOCUMENT } from '@angular/common';
import { computed, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { signalStore, withHooks, withMethods, withProps } from '@ngrx/signals';
import type { ReportFormat } from '@evidgate/sdk';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { downloadBlobFile } from '../../../shared/browser/download-file';
import { ReportAnnouncer } from '../../../shared/ui/report-document/report-announcer';
import { REPORT_DOWNLOAD_COPY as copy } from './report-view.copy';
import { ReportViewStore } from './report-view.store';

export interface ReportDownloadFailure {
  readonly format: ReportFormat;
  readonly error: ApiError;
}

interface DownloadState {
  readonly busy: ReportFormat | null;
  readonly failure: ReportDownloadFailure | null;
}

const IDLE: DownloadState = { busy: null, failure: null };

/** A response the data service refused (wrong name or media type) carries no API failure. */
function downloadError(cause: unknown): ApiError {
  if (isApiRequestError(cause)) return cause.error;
  return {
    kind: 'unexpected',
    status: 0,
    code: 'report_download_invalid',
    message: '',
    requestId: null,
    retryable: true,
    details: [],
    retryAfterSeconds: null,
  };
}

const isPdfWait = (failure: ReportDownloadFailure | null): boolean =>
  failure?.format === 'pdf' && failure.error.kind === 'rate_limited';

/** One file at a time; the request and its object URL do not outlive the view. */
export const ReportDownloadStore = signalStore(
  withProps(() => ({
    _data: inject(ReportsDataService),
    _session: inject(SessionStore),
    _document: inject(DOCUMENT),
    _announcer: inject(ReportAnnouncer),
    _view: inject(ReportViewStore),
    _route: inject(ActivatedRoute),
    _lifetime: new AbortController(),
    /** Replaced on each route change, so a request never outlives the visit that started it. */
    _visit: { request: new AbortController() },
    _state: signal<DownloadState>(IDLE),
    pdfWait: createRetryAfterWait(),
    retryWait: createRetryAfterWait(),
  })),
  withProps((store) => ({
    busy: computed(() => store._state().busy),
    failure: computed(() => store._state().failure),
  })),
  withMethods((store) => {
    const guarded = (format: ReportFormat): boolean =>
      store.busy() !== null || (format === 'pdf' && !store.pdfWait.ready());

    function fail(format: ReportFormat, error: ApiError): void {
      // 401 is the session relay's to show.
      if (error.kind === 'unauthenticated') {
        store._state.set(IDLE);
        return;
      }
      const wait = format === 'pdf' && error.kind === 'rate_limited' ? 'pdfWait' : 'retryWait';
      store[wait].start(error.retryAfterSeconds);
      store._state.set({ busy: null, failure: { format, error } });
    }

    /** Drops the pending request, the refusal and both waits of the report left behind. */
    function leaveVisit(): void {
      store._visit.request.abort();
      store._visit.request = new AbortController();
      store.pdfWait.clear();
      store.retryWait.clear();
      store._state.set(IDLE);
    }

    async function download(format: ReportFormat): Promise<void> {
      const scope = store._view.scope();
      if (!scope || !store._view.report() || guarded(format)) return;
      const lifetime = store._lifetime.signal;
      const visit = store._visit.request.signal;
      const current = (): boolean => !lifetime.aborted && !visit.aborted;
      const previous = store.failure();
      // The PDF button stays guarded during its wait, so its explanation stays with it.
      const kept = format !== 'pdf' && !store.pdfWait.ready() && isPdfWait(previous);
      store._state.set({ busy: format, failure: kept ? previous : null });
      store._announcer.message.set(copy.preparing(format));
      try {
        const file = await store._data.downloadReport(
          scope.projectId,
          scope.reportId,
          format,
          visit,
        );
        if (!current()) return;
        downloadBlobFile(store._document, file, lifetime);
        store._state.update((state) => ({ ...state, busy: null }));
        store._announcer.message.set(copy.started);
      } catch (cause) {
        if (current()) fail(format, downloadError(cause));
      }
    }

    return { guarded, download, leaveVisit };
  }),
  withHooks((store) => {
    let unsubscribe = (): void => undefined;
    const end = (): void => {
      store._lifetime.abort();
      store._visit.request.abort();
    };
    return {
      onInit: () => {
        const stopSession = store._session.onSessionEnd(end);
        const visits = store._route.paramMap.subscribe(() => store.leaveVisit());
        unsubscribe = () => {
          stopSession();
          visits.unsubscribe();
        };
      },
      onDestroy: () => {
        unsubscribe();
        end();
        store.pdfWait.clear();
        store.retryWait.clear();
      },
    };
  }),
);
