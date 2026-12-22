import { computed, inject, LOCALE_ID } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createIntent, type Intent } from '../../../core/http/intent';
import { createRetryAfterWait } from '../../../core/http/retry';
import {
  codePointLength,
  createBody,
  defaultDraft,
  MAX_SELECTED,
  MAX_TEXT,
  type BuilderField,
  type ReportDraft,
  type ReportSection,
} from './report-builder.model';
import { REPORT_BUILDER_COPY as copy } from './report-builder.copy';
import { refusalOf, type FieldErrors } from './report-builder-refusal';
import { blockedKind, ReportPickerStore, type BlockedKind } from './report-picker.store';

interface BuilderState {
  readonly projectId: string | null;
  readonly draft: ReportDraft;
  readonly pending: boolean;
  readonly failure: ApiError | null;
  readonly serverErrors: FieldErrors;
  /** Counts field refusals, so the form moves focus to its summary once for each. */
  readonly refusals: number;
  readonly denied: BlockedKind | null;
  /** The job this draft created; only then can "Try again" resend the draft. */
  readonly createdJobId: string | null;
}

const emptyState = (locale: string): BuilderState => ({
  projectId: null,
  draft: defaultDraft(locale),
  pending: false,
  failure: null,
  serverErrors: {},
  refusals: 0,
  denied: null,
  createdJobId: null,
});

const without = (errors: FieldErrors, field: BuilderField): FieldErrors =>
  Object.fromEntries(Object.entries(errors).filter(([key]) => key !== field));

/** The draft of one report and its single submission; the draft lives as long as the page. */
export const ReportBuilderStore = signalStore(
  withState(() => emptyState(inject(LOCALE_ID))),
  withProps(() => ({
    data: inject(ReportsDataService),
    picker: inject(ReportPickerStore),
    locale: inject(LOCALE_ID),
    wait: createRetryAfterWait(),
    // One key per intent: the same body resends it, a changed body or a settled answer drops it.
    io: { abort: new AbortController(), intent: null as Intent | null, signature: '' },
  })),
  withComputed((store) => {
    const selected = computed(() => store.picker.selection(store.draft().scopeKind));
    const clientErrors = computed<FieldErrors>(() => {
      const draft = store.draft();
      const count = selected().length;
      const errors: Partial<Record<BuilderField, string>> = {};
      if (count === 0) errors.selected_ids = copy.needSelection;
      else if (count > MAX_SELECTED) errors.selected_ids = copy.tooManySelected;
      if (draft.sections.length === 0) errors.sections = copy.needSection;
      if (codePointLength(draft.strategy) > MAX_TEXT) errors.strategy = copy.tooLong;
      if (codePointLength(draft.environment) > MAX_TEXT) errors.environment = copy.tooLong;
      return errors;
    });
    return {
      selected,
      clientErrors,
      waiting: computed(() => !store.wait.ready()),
    };
  }),
  withMethods((store) => {
    const edit = (field: BuilderField, draft: Partial<ReportDraft>): void => {
      patchState(store, {
        draft: { ...store.draft(), ...draft },
        serverErrors: without(store.serverErrors(), field),
      });
    };

    const reset = (projectId: string | null): void => {
      store.io.abort.abort();
      store.io.abort = new AbortController();
      store.io.intent = null;
      store.wait.clear();
      patchState(store, { ...emptyState(store.locale), projectId });
    };

    function refuse(error: ApiError): void {
      // The next attempt may only reuse the key while the server might still hold this request.
      if (!error.retryable || error.kind === 'idempotency_conflict') store.io.intent = null;
      const denied = blockedKind(error);
      if (denied) {
        patchState(store, { denied });
        return;
      }
      // The session relay signs the visitor in again; no local panel is drawn for it.
      if (error.kind === 'unauthenticated') return;
      store.wait.start(error.retryAfterSeconds);
      const refusal = refusalOf(error);
      if (refusal.reloadSelection) store.picker.reload(store.draft().scopeKind);
      patchState(store, {
        failure: refusal.failure,
        serverErrors: refusal.fields,
        refusals: store.refusals() + (refusal.failure ? 0 : 1),
      });
    }

    return {
      /** Sends the draft once; resolves to the new job's id, or `null` when nothing was created. */
      async submit(): Promise<string | null> {
        const projectId = store.projectId();
        if (!projectId || store.pending() || !store.wait.ready()) return null;
        if (Object.keys(store.clientErrors()).length > 0) return null;
        const body = createBody(store.draft(), store.selected());
        const signature = JSON.stringify(body);
        const intent =
          store.io.intent && store.io.signature === signature ? store.io.intent : createIntent();
        store.io.intent = intent;
        store.io.signature = signature;
        const { signal } = store.io.abort;
        patchState(store, { pending: true, failure: null, serverErrors: {} });
        try {
          const accepted = await store.data.createReport(
            projectId,
            body,
            intent.idempotencyKey,
            signal,
          );
          if (signal.aborted) return null;
          store.io.intent = null;
          patchState(store, { createdJobId: accepted.job_id });
          return accepted.job_id;
        } catch (error) {
          if (signal.aborted) return null;
          if (!isApiRequestError(error)) throw error;
          refuse(error.error);
          return null;
        } finally {
          if (!signal.aborted) patchState(store, { pending: false });
        }
      },
      /** Field error to show: the server's last refusal, else what the client can see. */
      errorFor(field: BuilderField): string | null {
        return store.serverErrors()[field] ?? store.clientErrors()[field] ?? null;
      },
      setScope(scopeKind: ReportDraft['scopeKind']): void {
        patchState(store, { serverErrors: without(store.serverErrors(), 'selected_ids') });
        edit('scope_kind', { scopeKind });
      },
      selectionChanged(): void {
        patchState(store, { serverErrors: without(store.serverErrors(), 'selected_ids') });
      },
      toggleSection(section: ReportSection, on: boolean): void {
        const rest = store.draft().sections.filter((entry) => entry !== section);
        edit('sections', { sections: on ? [...rest, section] : rest });
      },
      setLanguage(language: ReportDraft['language']): void {
        edit('language', { language });
      },
      setStrategy(strategy: string): void {
        edit('strategy', { strategy });
      },
      setEnvironment(environment: string): void {
        edit('environment', { environment });
      },
      open(projectId: string): void {
        if (store.projectId() !== projectId) reset(projectId);
      },
      close(): void {
        reset(null);
      },
      /** A fresh report in the same project. */
      startOver(): void {
        reset(store.projectId());
      },
    };
  }),
  withHooks({ onDestroy: (store) => store.io.abort.abort() }),
);
