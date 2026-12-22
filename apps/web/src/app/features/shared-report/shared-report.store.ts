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
import { ReportsDataService } from '../../core/data/reports-data.service';
import { isApiRequestError } from '../../core/http/api-error';
import { createRetryAfterWait } from '../../core/http/retry';
import { parseReportDocument } from '../../shared/ui/report-document/report-document';

/** What a header value may carry; anything else cannot be a token the server issued. */
const TOKEN = /^[\x21-\x7e]{1,512}$/;

/** The report behind the token in the address fragment, read without a session. */
export const SharedReportStore = signalStore(
  withState({ tick: 0 }),
  withProps(() => ({
    _data: inject(ReportsDataService),
    _route: inject(ActivatedRoute),
    _wait: createRetryAfterWait(),
  })),
  withProps((store) => {
    const fragment = toSignal(store._route.fragment, { requireSync: true });
    const token = computed(() => {
      const value = fragment() ?? '';
      return TOKEN.test(value) ? value : null;
    });
    const read = resource({
      params: () => {
        const value = token();
        return value === null ? undefined : { token: value, tick: store.tick() };
      },
      loader: async ({ params, abortSignal }) => {
        try {
          return await store._data.readShared(params.token, abortSignal);
        } catch (cause) {
          if (!abortSignal.aborted && isApiRequestError(cause))
            store._wait.start(cause.error.retryAfterSeconds);
          throw cause;
        }
      },
    });
    return { _token: token, _read: read };
  }),
  withProps((store) => {
    const report = computed(() => (store._read.hasValue() ? store._read.value() : null));
    const error = computed(() => {
      const failure = store._read.error();
      return isApiRequestError(failure) ? failure.error : null;
    });
    /** A missing, malformed, unknown, expired and revoked link all read the same. */
    const unavailable = computed(() => store._token() === null || error()?.kind === 'not_found');
    return {
      report,
      error,
      unavailable,
      status: computed<'loading' | 'ready' | 'error'>(() => {
        if (unavailable()) return 'ready';
        if (store._read.error()) return 'error';
        return report() ? 'ready' : 'loading';
      }),
      /** Null for a snapshot this version cannot display. */
      document: computed(() => {
        const current = report();
        return current ? parseReportDocument(current.payload) : null;
      }),
      retryEligible: store._wait.ready,
    };
  }),
  withMethods((store) => ({
    retry(): void {
      if (store._wait.ready()) patchState(store, { tick: store.tick() + 1 });
    },
  })),
  withHooks({ onDestroy: (store) => store._wait.clear() }),
);
