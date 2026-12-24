import { DOCUMENT } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  Injector,
  signal,
  untracked,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { ReportPickerStore } from '../reports/report-picker.store';
import { ManualRunCasePickerComponent } from './manual-run-case-picker.component';
import { refusedAt, selectionWords, textFieldWords } from './manual-run-create.errors';
import type { CreateResult, CreateSelection, SelectionMode } from './manual-run-create.model';
import { ManualRunCreateStore } from './manual-run-create.store';
import { ManualRunReferenceFieldComponent } from './manual-run-reference-field.component';
import { ManualRunSelectionComponent } from './manual-run-selection.component';
import {
  BUILD_LABEL_MAX,
  CASE_SELECT_MAX,
  NAME_MAX,
  REQUIREMENT_SELECT_MAX,
} from './manual-run.model';
import { ManualRunsRoute } from './manual-runs-route';
import {
  MANUAL_RUN_COPY,
  MANUAL_RUN_CREATE_COPY,
  manualRunMoreLoaded,
  manualRunSelected,
  referenceSentence,
} from './manual-runs.copy';

const IDS = {
  name: 'manual-run-name',
  buildLabel: 'manual-run-build',
  selection: 'manual-run-selection',
  environment: 'manual-run-environment',
  release: 'manual-run-release',
} as const;

/**
 * `manual-runs/new`: name the run, choose its cases and start it. `?node_id=` and
 * `?requirement_id=` preselect the cases.
 */
@Component({
  selector: 'app-manual-run-create-page',
  templateUrl: './manual-run-create.page.html',
  providers: [ManualRunsRoute, ReportPickerStore, ManualRunCreateStore],
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmInput,
    HlmLabel,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    PageHeaderComponent,
    SectionHeaderComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    LiveStatusComponent,
    ShellIconComponent,
    ManualRunCasePickerComponent,
    ManualRunReferenceFieldComponent,
    ManualRunSelectionComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-5)' },
})
export class ManualRunCreatePage {
  protected readonly store = inject(ManualRunCreateStore);
  protected readonly route = inject(ManualRunsRoute);
  private readonly picker = inject(ReportPickerStore);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap, { requireSync: true });

  protected readonly copy = MANUAL_RUN_CREATE_COPY;
  protected readonly shared = MANUAL_RUN_COPY;
  protected readonly ids = IDS;
  protected readonly announcement = signal('');

  /** How many ids the active mode has chosen. */
  private readonly chosen = computed(() => {
    const mode = this.store.draft().mode;
    if (mode === 'cases') return this.store.selectedCaseIds().length;
    return this.picker.selection(mode === 'requirements' ? mode : 'feature_nodes').length;
  });
  protected readonly feedback = createFormFeedback([
    {
      id: IDS.name,
      label: MANUAL_RUN_COPY.name,
      error: () =>
        textFieldWords(this.store.fieldErrors().name, MANUAL_RUN_CREATE_COPY.needName, NAME_MAX),
    },
    {
      id: IDS.buildLabel,
      label: MANUAL_RUN_COPY.build,
      error: () =>
        textFieldWords(
          this.store.fieldErrors().buildLabel,
          MANUAL_RUN_CREATE_COPY.needBuild,
          BUILD_LABEL_MAX,
        ),
    },
    {
      id: IDS.selection,
      label: MANUAL_RUN_CREATE_COPY.sectionCases,
      error: () =>
        selectionWords(this.store.selectionError(), this.chosen()) ??
        refusedAt(this.store.failure(), 'selection'),
    },
    {
      id: IDS.environment,
      label: MANUAL_RUN_CREATE_COPY.environmentId,
      error: () => textFieldWords(this.store.fieldErrors().environmentId, '', 0),
    },
    {
      id: IDS.release,
      label: MANUAL_RUN_CREATE_COPY.releaseId,
      error: () =>
        textFieldWords(this.store.fieldErrors().releaseId, '', 0) ??
        refusedAt(this.store.failure(), 'release'),
    },
  ]);
  protected readonly fields = this.fieldsByName();
  /** The case limit is said as soon as it is hit, not only after a submit. */
  protected readonly selectionMessage = computed(() => {
    const problem = this.store.selectionError();
    return problem?.kind === 'case-limit'
      ? selectionWords(problem, CASE_SELECT_MAX)
      : this.fields.selection.correction();
  });
  /** The preselected item's path, only while it is still what the run would take. */
  protected readonly prefill = computed(() => {
    const path = this.store.prefillPath();
    if (!path) return null;
    const mode = this.store.draft().mode;
    const nodeId = this.store.prefillNodeId();
    const requirementId = this.store.prefillRequirementId();
    const node =
      mode === 'feature_node' && this.picker.selection('feature_nodes')[0] === nodeId && !!nodeId;
    const requirement =
      mode === 'requirements' &&
      !!requirementId &&
      this.picker.selection('requirements').includes(requirementId);
    if (!node && !requirement) return null;
    return { label: node ? this.copy.nodeChosen : null, path: escapeFormatChars(path.join(' / ')) };
  });
  /** Refusals that belong to no field. */
  protected readonly formFailure = computed(() => {
    const failure = this.store.failure();
    if (!failure || failure.kind === 'unknown') return null;
    if (failure.kind === 'not-found') return { title: this.copy.notFound, failure };
    return failure.place === 'form' ? { title: this.copy.failed, failure } : null;
  });

  constructor() {
    effect(() => {
      const projectId = this.route.canWrite() ? (this.route.scope()?.projectId ?? null) : null;
      untracked(() => this.open(projectId));
    });
    effect(() => {
      const id = this.store.prefillNodeId();
      if (id) untracked(() => this.preselect('feature_nodes', id));
    });
    effect(() => {
      const id = this.store.prefillRequirementId();
      if (id) untracked(() => this.preselect('requirements', id));
    });
    effect(() => {
      const words = referenceSentence(this.store.releaseCheck());
      if (words) this.announcement.set(words);
    });
    effect(() => {
      const words = referenceSentence(this.store.environmentCheck());
      if (words) this.announcement.set(words);
    });
  }

  private open(projectId: string | null): void {
    this.store.open(projectId);
    this.feedback.reset();
    this.announcement.set('');
    if (!projectId) {
      this.picker.close();
      return;
    }
    this.picker.open(projectId);
    const nodeId = this.query().get('node_id');
    const requirementId = this.query().get('requirement_id');
    if (nodeId || requirementId) void this.store.prefill({ nodeId, requirementId });
  }

  private preselect(scope: 'feature_nodes' | 'requirements', id: string): void {
    this.picker.clear(scope);
    if (scope === 'requirements') this.picker.toggleRequirement(id, true);
    else this.picker.toggleNode(id, true);
  }

  private fieldsByName() {
    const [name, buildLabel, selection, environment, release] = this.feedback.fields;
    if (!name || !buildLabel || !selection || !environment || !release) {
      throw new Error('The manual run form lost a field');
    }
    return { name, buildLabel, selection, environment, release };
  }

  protected typed(field: 'name' | 'buildLabel', event: Event): void {
    if (!(event.target instanceof HTMLInputElement)) return;
    const value = event.target.value;
    this.store.patch(field === 'name' ? { name: value } : { buildLabel: value });
  }

  protected chooseMode(mode: SelectionMode): void {
    this.store.patch({ mode });
    if (mode === 'cases' && this.store.caseStatus() === 'idle') void this.store.loadCases();
  }

  protected selectionChanged(): void {
    this.store.selectionChanged();
    this.announceSelection();
  }

  protected toggleCase(choice: { readonly id: string; readonly on: boolean }): void {
    this.store.toggleCase(choice.id, choice.on);
    this.announceSelection();
  }

  protected selectShown(): void {
    this.store.selectShown();
    this.announceSelection();
  }

  protected clearCases(): void {
    this.store.clearCases();
    this.announceSelection();
  }

  private announceSelection(): void {
    const mode = this.store.draft().mode;
    if (mode === 'feature_node') return;
    const max = mode === 'cases' ? CASE_SELECT_MAX : REQUIREMENT_SELECT_MAX;
    this.announcement.set(manualRunSelected(this.chosen(), max));
  }

  protected async loadMoreCases(): Promise<void> {
    const before = this.store.caseItems().length;
    await this.store.loadMore();
    const added = this.store.caseItems().length - before;
    if (added > 0) this.announcement.set(manualRunMoreLoaded(added));
  }

  protected checkRelease(): void {
    this.fields.release.blur();
    void this.store.checkRelease();
  }

  protected checkEnvironment(): void {
    this.fields.environment.blur();
    void this.store.checkEnvironment();
  }

  private selection(): CreateSelection {
    return {
      nodeId: this.picker.selection('feature_nodes')[0] ?? null,
      requirementIds: this.picker.selection('requirements'),
      caseIds: this.store.selectedCaseIds(),
    };
  }

  /** The store validates and sends; the page moves focus to what has to be read next. */
  protected async submit(event?: Event): Promise<void> {
    event?.preventDefault();
    if (!this.route.canWrite() || this.store.submitState() === 'sending') return;
    const releasePending = this.store.releaseUnchecked();
    const environmentPending = this.store.environmentUnchecked();
    const pending = this.store.submit(this.selection());
    if (!this.feedback.submit()) return;
    // A first press on an unchecked id only checks it; show that answer before the second press.
    if (environmentPending && this.store.submitState() !== 'sending') {
      if (releasePending) void this.store.checkRelease();
      this.focusAfterRender(`${IDS.environment}-result`);
      return;
    }
    if (releasePending && this.store.submitState() !== 'sending') {
      this.focusAfterRender(`${IDS.release}-result`);
      return;
    }
    const created = await pending;
    if (created) await this.openRun(created);
    else this.focusRefusal();
  }

  private focusRefusal(): void {
    const failure = this.store.failure();
    if (!failure) return;
    if (failure.kind === 'unknown') this.focusAfterRender('manual-run-unknown-retry');
    // A refused field is listed in the summary; the other refusals have their own message.
    else if (!this.feedback.submit()) return;
    else this.focusAfterRender('manual-run-failure');
  }

  private focusAfterRender(id: string): void {
    afterNextRender(() => this.document.getElementById(id)?.focus(), { injector: this.injector });
  }

  private async openRun(created: CreateResult): Promise<void> {
    const link = this.route.commands('manual-runs', created.runId);
    if (!link) return;
    const { retired, not_approved: notApproved } = created.excluded;
    await this.router.navigate(link, {
      state: { created: { caseCount: created.caseCount, retired, notApproved } },
    });
  }
}
