import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  Injector,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import {
  ReportPickerListComponent,
  type PickerCheck,
} from '../reports/report-picker-list.component';
import { REPORT_PICKER_COPY } from '../reports/report-picker.copy';
import { ReportPickerStore, ROOT_BRANCH } from '../reports/report-picker.store';
import type { SelectionMode } from './manual-run-create.model';
import { REQUIREMENT_SELECT_MAX } from './manual-run.model';
import { ManualRunsRoute } from './manual-runs-route';
import {
  MANUAL_RUN_CASE_COPY,
  MANUAL_RUN_CREATE_COPY,
  manualRunLimit,
  manualRunSelected,
} from './manual-runs.copy';

/**
 * Where the run takes its cases from. Node and requirement choices live in the page's picker store;
 * the chosen-cases picker is projected by the page.
 */
@Component({
  selector: 'app-manual-run-selection',
  templateUrl: './manual-run-selection.component.html',
  imports: [
    RouterLink,
    HlmButton,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    InlineFeedbackComponent,
    RequestStateComponent,
    ReportPickerListComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
})
export class ManualRunSelectionComponent {
  protected readonly picker = inject(ReportPickerStore);
  private readonly route = inject(ManualRunsRoute);
  private readonly injector = inject(Injector);

  readonly mode = input.required<SelectionMode>();
  readonly error = input<string | null>(null);
  /** The id of the group the form's error summary links to. */
  readonly groupId = input.required<string>();
  /** A create is in flight: the choices cannot change until it is answered. */
  readonly locked = input(false);
  readonly modeChange = output<SelectionMode>();
  /** A node or requirement choice changed. */
  readonly changed = output<void>();

  protected readonly copy = MANUAL_RUN_CREATE_COPY;
  protected readonly pickerCopy = REPORT_PICKER_COPY;
  protected readonly clearLabel = MANUAL_RUN_CASE_COPY.clear;
  private readonly limitRefused = signal(false);
  protected readonly limit = computed(() =>
    this.limitRefused() ? manualRunLimit(REQUIREMENT_SELECT_MAX) : null,
  );
  protected readonly isRequirements = computed(() => this.mode() === 'requirements');
  private readonly root = computed(() => this.picker.branches()[ROOT_BRANCH]);
  protected readonly items = computed(() =>
    this.isRequirements() ? this.picker.requirementItems() : this.picker.nodeItems(),
  );
  protected readonly requirementCount = computed(() =>
    manualRunSelected(this.picker.requirementSelection().length, REQUIREMENT_SELECT_MAX),
  );
  protected readonly status = computed<'loading' | 'error' | 'empty' | 'ready'>(() => {
    if (this.isRequirements()) {
      const state = this.picker.requirementsStatus();
      if (state === 'idle' || state === 'loading') return 'loading';
      if (state === 'error') return 'error';
      return this.picker.requirements().rows.length === 0 ? 'empty' : 'ready';
    }
    const page = this.root();
    if (page && page.items.length > 0) return 'ready';
    if (page?.status === 'error') return 'error';
    return page?.status === 'ready' ? 'empty' : 'loading';
  });
  protected readonly emptyLink = computed(() =>
    this.isRequirements() ? this.route.commands('requirements') : this.route.commands(),
  );
  protected readonly rootMore = computed(() =>
    this.isRequirements()
      ? this.picker.requirements().nextCursor !== null
      : !!this.root()?.nextCursor,
  );
  protected readonly rootBusy = computed(() =>
    this.isRequirements() ? this.picker.loadingMore() : this.root()?.status === 'loading',
  );
  protected readonly rootFailed = computed(() =>
    this.isRequirements() ? this.picker.moreError() : this.root()?.status === 'error',
  );
  protected readonly capped = computed(() =>
    this.isRequirements() ? this.picker.requirements().capped : this.root()?.status === 'capped',
  );
  protected readonly modeLabel = (value: unknown): string => {
    if (value === 'requirements') return this.copy.modeRequirements;
    return value === 'cases' ? this.copy.modeCases : this.copy.modeNode;
  };

  constructor() {
    effect(() => {
      const mode = this.mode();
      if (mode === 'cases' || !this.picker.projectId()) return;
      untracked(() => this.picker.ensure(mode === 'requirements' ? mode : 'feature_nodes'));
    });
  }

  protected chooseMode(value: unknown): void {
    if (value !== 'feature_node' && value !== 'requirements' && value !== 'cases') return;
    if (this.locked() || value === this.mode()) return;
    this.limitRefused.set(false);
    this.modeChange.emit(value);
  }

  protected check(choice: PickerCheck): void {
    if (this.locked()) return;
    if (this.isRequirements()) this.checkRequirement(choice);
    else this.checkNode(choice);
  }

  /** A run takes one node with its branch, so a new choice replaces the last. */
  private checkNode({ id, checked }: PickerCheck): void {
    this.picker.clear('feature_nodes');
    if (checked) this.picker.toggleNode(id, true);
    this.changed.emit();
  }

  private checkRequirement({ id, checked }: PickerCheck): void {
    const full = this.picker.requirementSelection().length >= REQUIREMENT_SELECT_MAX;
    this.limitRefused.set(checked && full);
    this.picker.toggleRequirement(id, checked);
    if (checked && full) {
      // The box already shows its tick; render the row chosen, then take it back.
      afterNextRender(() => this.picker.toggleRequirement(id, false), { injector: this.injector });
      return;
    }
    this.changed.emit();
  }

  protected expand(id: string): void {
    if (this.isRequirements()) this.picker.expandRequirement(id);
    else this.picker.expandNode(id);
  }

  protected clearRequirements(): void {
    if (this.locked() || this.picker.requirementSelection().length === 0) return;
    this.limitRefused.set(false);
    this.picker.clear('requirements');
    this.changed.emit();
  }

  protected filter(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.picker.setFilter(event.target.value);
  }

  protected loadMore(): void {
    if (this.rootBusy()) return;
    if (this.isRequirements()) void this.picker.moreRequirements();
    else void this.picker.loadNodes(ROOT_BRANCH);
  }

  protected retryRoot(): void {
    if (this.isRequirements()) void this.picker.loadRequirements();
    else void this.picker.loadNodes(ROOT_BRANCH);
  }
}
