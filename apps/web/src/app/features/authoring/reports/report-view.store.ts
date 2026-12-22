import { computed, inject, resource } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { EDITOR_READ } from '../editor/editor.model';
import { parseReportDocument } from '../../../shared/ui/report-document/report-document';

/** Issuing, listing and revoking share links of a report need this grant. */
const SHARE_WRITE = 'project:write';

/** One stored report: its snapshot, the parsed document and the read's refusal. */
export const ReportViewStore = signalStore(
  withState({ tick: 0 }),
  withProps(() => ({
    _data: inject(ReportsDataService),
    _session: inject(SessionStore),
    _route: inject(ActivatedRoute),
    _wait: createRetryAfterWait(),
  })),
  withProps((store) => {
    const params = toSignal(store._route.paramMap, { requireSync: true });
    const canRead = computed(() => store._session.has(EDITOR_READ));
    const scope = computed(() => {
      const orgId = store._session.currentOrg()?.id;
      const projectId = store._session.currentProject()?.id;
      const reportId = params().get('reportId');
      return canRead() && orgId && projectId && reportId
        ? { orgId, projectId, reportId }
        : undefined;
    });
    const detail = resource({
      params: () => {
        const current = scope();
        return current ? { ...current, tick: store.tick() } : undefined;
      },
      loader: async ({ params: current, abortSignal }) => {
        try {
          return await store._data.getReport(current.projectId, current.reportId, abortSignal);
        } catch (cause) {
          if (!abortSignal.aborted && isApiRequestError(cause))
            store._wait.start(cause.error.retryAfterSeconds);
          throw cause;
        }
      },
    });
    const canShare = computed(() => store._session.has(SHARE_WRITE));
    return { canRead, canShare, scope, _detail: detail };
  }),
  withProps((store) => {
    const report = computed(() => (store._detail.hasValue() ? store._detail.value() : null));
    return {
      report,
      status: computed<'loading' | 'ready' | 'error'>(() => {
        if (store._detail.error()) return 'error';
        return report() ? 'ready' : 'loading';
      }),
      error: computed(() => {
        const failure = store._detail.error();
        return isApiRequestError(failure) ? failure.error : null;
      }),
      /** Null for a snapshot this version cannot display; the files are still offered. */
      document: computed(() => {
        const current = report();
        return current ? parseReportDocument(current.payload) : null;
      }),
      retryEligible: store._wait.ready,
      historyLink: computed(() => {
        const current = store.scope();
        return current
          ? ['/orgs', current.orgId, 'projects', current.projectId, 'authoring', 'reports']
          : null;
      }),
    };
  }),
  withMethods((store) => ({
    retry(): void {
      if (store._wait.ready()) patchState(store, { tick: store.tick() + 1 });
    },
  })),
  withHooks({ onDestroy: (store) => store._wait.clear() }),
);
