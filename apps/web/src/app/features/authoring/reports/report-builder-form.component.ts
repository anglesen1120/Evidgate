import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  output,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader } from '@evidgate/ui/card';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { createFormFeedback, type FieldFeedback } from '../../../shared/forms/form-feedback';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { RUN_BIND_COPY } from '../manual-runs/manual-run.copy';
import { ManualRunReferenceFieldComponent } from '../manual-runs/manual-run-reference-field.component';
import { MANUAL_RUN_REFERENCE_COPY } from '../manual-runs/manual-runs.copy';
import { ReportBuilderRoute } from './report-builder-route';
import {
  BUILDER_FIELDS,
  BUILDER_IDS,
  codePointLength,
  sectionsFor,
  type BuilderField,
  type ReportSection,
} from './report-builder.model';
import { REPORT_BUILDER_COPY as copy, REPORT_RUN_WORDS, textCount } from './report-builder.copy';
import { failureAction, failureMessage } from './report-builder-refusal';
import { ReportBuilderStore } from './report-builder.store';
import { ReportManualRunStore } from './report-manual-run.store';
import { ReportPickerComponent } from './report-picker.component';

type TextField = 'strategy' | 'environment';

const LABELS: Readonly<Record<BuilderField, string>> = {
  scope_kind: copy.scope,
  selected_ids: copy.selection,
  sections: copy.sections,
  language: copy.language,
  strategy: copy.strategy,
  environment: copy.environment,
};

/** The create form; validation stays here, the request and its answer live in the store. */
@Component({
  selector: 'app-report-builder-form',
  templateUrl: './report-builder-form.component.html',
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmCheckbox,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    RetryAfterComponent,
    SectionHeaderComponent,
    InlineFeedbackComponent,
    ReportPickerComponent,
    ManualRunReferenceFieldComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
})
export class ReportBuilderFormComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly route = inject(ReportBuilderRoute);
  protected readonly store = inject(ReportBuilderStore);
  protected readonly manualRun = inject(ReportManualRunStore);

  /** The form is valid and the visitor asked to create the report. */
  readonly submitRequested = output<void>();

  protected readonly copy = copy;
  protected readonly escape = escapeFormatChars;
  protected readonly ids = BUILDER_IDS;
  /** Words for a fixed run that cannot be shown by name. */
  protected readonly runWords = computed(() => {
    const status = this.manualRun.status();
    return status === 'none' || status === 'ready' ? '' : REPORT_RUN_WORDS[status];
  });
  /** A still-open run is closed on its own page, so the refusal leads there. */
  protected readonly openRunLink = computed(() => {
    const runId = this.manualRun.runId();
    return this.manualRun.status() === 'open' && runId
      ? this.route.commands('manual-runs', runId)
      : null;
  });
  protected readonly sections = computed(() =>
    sectionsFor(this.store.fixedRun() ? 'manual_run' : this.store.draft().scopeKind),
  );
  protected readonly sectionLabels: Readonly<Record<ReportSection, string>> = {
    test_plan: copy.testPlan,
    test_cases: copy.testCases,
    traceability: copy.traceability,
    execution: copy.execution,
    automated_results: copy.automatedResults,
  };
  protected readonly releaseIdLabel = RUN_BIND_COPY.releaseId;
  protected readonly texts: readonly { readonly field: TextField; readonly label: string }[] = [
    { field: 'strategy', label: copy.strategy },
    { field: 'environment', label: copy.environment },
  ];
  protected readonly counts = computed(() => ({
    strategy: textCount(codePointLength(this.store.draft().strategy)),
    environment: textCount(codePointLength(this.store.draft().environment)),
  }));
  protected readonly scopeLabel = (value: unknown): string => {
    if (value === 'release') return copy.release;
    return value === 'requirements' ? copy.requirements : copy.featureNodes;
  };
  protected readonly languageLabel = (value: unknown): string =>
    value === 'vi' ? copy.vietnamese : copy.english;

  protected readonly feedback = createFormFeedback(
    BUILDER_FIELDS.map((field) => ({
      id: BUILDER_IDS[field],
      label: LABELS[field],
      describedBy:
        field === 'strategy' || field === 'environment' ? BUILDER_IDS[field] + '-count' : null,
      error: () => this.store.errorFor(field),
    })),
  );
  protected readonly fields = this.fieldsByName();

  /** The summary names a release selection the way its field does. */
  protected readonly summaryFeedback: typeof this.feedback = {
    ...this.feedback,
    summary: computed(() => {
      const links = this.feedback.summary();
      if (this.store.fixedRun() || this.store.draft().scopeKind !== 'release') return links;
      return links.map((link) =>
        link.id === BUILDER_IDS.selected_ids ? { ...link, label: this.releaseIdLabel } : link,
      );
    }),
  };

  /** A malformed id is named as soon as it is checked, before any submit. */
  protected readonly releaseError = computed(
    () =>
      this.fields.selected_ids.correction() ??
      (this.store.releaseRef.malformed() ? MANUAL_RUN_REFERENCE_COPY.invalid : null),
  );

  protected readonly retryPanel = computed(() => {
    const failure = this.store.failure();
    if (failure?.kind === 'rate_limited') return { kind: 'rate_limited' as const };
    return failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null
      ? { kind: 'unavailable' as const }
      : null;
  });
  protected readonly message = computed(() => {
    const failure = this.store.failure();
    return failure ? failureMessage(failure) : undefined;
  });
  protected readonly action = computed(() => {
    const failure = this.store.failure();
    return failure ? failureAction(failure) : null;
  });

  constructor() {
    // A server refusal of a field moves focus to the summary, exactly like a client refusal.
    effect(() => {
      if (this.store.refusals() === 0) return;
      untracked(() => {
        if (Object.keys(this.store.serverErrors()).length > 0) this.feedback.submit();
      });
    });
  }

  private fieldsByName(): Readonly<Record<BuilderField, FieldFeedback>> {
    const [scope_kind, selected_ids, sections, language, strategy, environment] =
      this.feedback.fields;
    if (!scope_kind || !selected_ids || !sections || !language || !strategy || !environment) {
      throw new Error('The report form lost a field');
    }
    return { scope_kind, selected_ids, sections, language, strategy, environment };
  }

  protected send(event?: Event): void {
    event?.preventDefault();
    if (!this.policy.allowsMutation() || this.store.pending() || this.store.waiting()) return;
    if (this.store.withheld()) return;
    if (this.feedback.submit()) this.submitRequested.emit();
  }

  protected retryRun(): void {
    const projectId = this.route.scope()?.projectId;
    const runId = this.route.manualRunId();
    if (projectId && runId !== null) void this.manualRun.read(projectId, runId);
  }

  protected chooseScope(value: unknown): void {
    if (value === 'feature_nodes' || value === 'requirements' || value === 'release') {
      this.store.setScope(value);
    }
  }

  protected chooseLanguage(value: unknown): void {
    if (value === 'vi' || value === 'en') this.store.setLanguage(value);
  }

  protected typed(field: TextField, event: Event): void {
    if (!(event.target instanceof HTMLTextAreaElement)) return;
    if (field === 'strategy') this.store.setStrategy(event.target.value);
    else this.store.setEnvironment(event.target.value);
  }
}
