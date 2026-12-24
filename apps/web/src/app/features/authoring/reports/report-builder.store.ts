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
import { isUuid } from '../manual-runs/manual-run.model';
import { MANUAL_RUN_REFERENCE_COPY } from '../manual-runs/manual-runs.copy';
import { ReleaseReferenceStore } from '../manual-runs/release-reference.store';
import {
  codePointLength,
  createBody,
  defaultDraft,
  MAX_SELECTED,
  MAX_TEXT,
  withScope,
  type BuilderField,
  type ReportDraft,
  type ReportSection,
} from './report-builder.model';
import { REPORT_BUILDER_COPY as copy } from './report-builder.copy';
import { refusalOf, type FieldErrors } from './report-builder-refusal';
import { ReportManualRunStore } from './report-manual-run.store';
import { blockedKind, ReportPickerStore, type BlockedKind } from './report-picker.store';

/** `ignored`: one is already pending, or the answer no longer matters; nothing to react to. */
export type SubmitOutcome = { readonly jobId: string } | 'refused' | 'ignored';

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

const without = (errors: FieldErrors, ...fields: readonly BuilderField[]): FieldErrors =>
  Object.fromEntries(
    Object.entries(errors).filter(([key]) => !fields.includes(key as BuilderField)),
  );

/** The draft of one report and its single submission; the draft lives as long as the page. */
export const ReportBuilderStore = signalStore(
  withState(() => emptyState(inject(LOCALE_ID))),
  withProps(() => ({
    data: inject(ReportsDataService),
    picker: inject(ReportPickerStore),
    manualRun: inject(ReportManualRunStore),
    releaseRef: inject(ReleaseReferenceStore),
    locale: inject(LOCALE_ID),
    wait: createRetryAfterWait(),
    // One key per intent: the same body resends it, a changed body or a settled answer drops it.
    io: { abort: new AbortController(), intent: null as Intent | null, signature: '' },
  })),
  withComputed((store) => {
    const fixedRun = computed(() => store.manualRun.status() !== 'none');
    const selected = computed(() => {
      if (fixedRun()) {
        const runId = store.manualRun.runId();
        return store.manualRun.status() === 'ready' && runId ? [runId] : [];
      }
      const scopeKind = store.draft().scopeKind;
      if (scopeKind !== 'release') return store.picker.selection(scopeKind);
      const releaseId = store.releaseRef.releaseId().trim();
      return isUuid(releaseId) ? [releaseId] : [];
    });
    /** Why nothing is selected yet; a release is one typed id. */
    const nothingSelected = (): string => {
      if (store.draft().scopeKind !== 'release') return copy.needSelection;
      return store.releaseRef.releaseId().trim() === ''
        ? copy.needRelease
        : MANUAL_RUN_REFERENCE_COPY.invalid;
    };
    const clientErrors = computed<FieldErrors>(() => {
      const draft = store.draft();
      const count = selected().length;
      const errors: Partial<Record<BuilderField, string>> = {};
      // A run that cannot be sent is explained where it is shown, and the form has no submit.
      if (count === 0 && !fixedRun()) errors.selected_ids = nothingSelected();
      else if (count > MAX_SELECTED) errors.selected_ids = copy.tooManySelected;
      if (draft.sections.length === 0) errors.sections = copy.needSection;
      if (codePointLength(draft.strategy) > MAX_TEXT) errors.strategy = copy.tooLong;
      if (codePointLength(draft.environment) > MAX_TEXT) errors.environment = copy.tooLong;
      return errors;
    });
    return {
      fixedRun,
      selected,
      clientErrors,
      /** A fixed run that is not a readable closed run leaves nothing to create. */
      withheld: computed(() => fixedRun() && store.manualRun.status() !== 'ready'),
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
      store.releaseRef.setReleaseId('');
      patchState(store, { ...emptyState(store.locale), projectId });
    };

    /** `submitted` is the chosen scope that was sent; `null` for the fixed manual run. */
    function refuse(error: ApiError, submitted: ReportDraft['scopeKind'] | null): void {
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
      const refusal = refusalOf(error, submitted);
      if (refusal.reloadSelection && submitted) {
        if (submitted !== 'release') store.picker.reload(submitted);
        else void store.releaseRef.verify(store.projectId() ?? undefined);
      }
      const draft = store.draft();
      patchState(store, {
        // A refused selection is explained under the scope that was sent, not one picked since.
        draft: refusal.fields.selected_ids && submitted ? withScope(draft, submitted) : draft,
        failure: refusal.failure,
        serverErrors: refusal.fields,
        refusals: store.refusals() + (refusal.failure ? 0 : 1),
      });
    }

    return {
      /** Sends the draft once; `refused` means the form has something to explain. */
      async submit(): Promise<SubmitOutcome> {
        const projectId = store.projectId();
        if (!projectId || store.pending()) return 'ignored';
        if (!store.wait.ready() || Object.keys(store.clientErrors()).length > 0) return 'refused';
        if (store.withheld()) return 'refused';
        const scopeKind = store.fixedRun() ? null : store.draft().scopeKind;
        const body = createBody(store.draft(), store.selected(), scopeKind ?? 'manual_run');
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
          if (signal.aborted) return 'ignored';
          store.io.intent = null;
          patchState(store, { createdJobId: accepted.job_id });
          return { jobId: accepted.job_id };
        } catch (error) {
          if (signal.aborted) return 'ignored';
          if (!isApiRequestError(error)) throw error;
          refuse(error.error, scopeKind);
          return 'refused';
        } finally {
          if (!signal.aborted) patchState(store, { pending: false });
        }
      },
      /** Field error to show: the server's last refusal, else what the client can see. */
      errorFor(field: BuilderField): string | null {
        return store.serverErrors()[field] ?? store.clientErrors()[field] ?? null;
      },
      setScope(scopeKind: ReportDraft['scopeKind']): void {
        patchState(store, {
          draft: withScope(store.draft(), scopeKind),
          serverErrors: without(store.serverErrors(), 'scope_kind', 'selected_ids', 'sections'),
        });
      },
      selectionChanged(): void {
        patchState(store, { serverErrors: without(store.serverErrors(), 'selected_ids') });
      },
      setReleaseId(releaseId: string): void {
        store.releaseRef.setReleaseId(releaseId);
        patchState(store, { serverErrors: without(store.serverErrors(), 'selected_ids') });
      },
      checkRelease(): void {
        const projectId = store.projectId();
        if (projectId) void store.releaseRef.verify(projectId);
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
