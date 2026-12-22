import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ReportBuilderRoute } from './report-builder-route';
import { BUILDER_IDS, type BuilderScope } from './report-builder.model';
import { ReportPickerListComponent, type PickerCheck } from './report-picker-list.component';
import { REPORT_PICKER_COPY, selectedCount } from './report-picker.copy';
import { ReportPickerStore, ROOT_BRANCH } from './report-picker.store';

/** The multi-select of one scope; the rows and the selection live in the page's picker store. */
@Component({
  selector: 'app-report-picker',
  templateUrl: './report-picker.component.html',
  imports: [
    RouterLink,
    HlmButton,
    HlmInput,
    HlmLabel,
    InlineFeedbackComponent,
    RequestStateComponent,
    ReportPickerListComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class ReportPickerComponent {
  private readonly route = inject(ReportBuilderRoute);
  protected readonly store = inject(ReportPickerStore);

  readonly scope = input.required<BuilderScope>();
  readonly error = input<string | null>(null);
  /** The visitor changed the selection. */
  readonly changed = output<void>();

  protected readonly ids = BUILDER_IDS;
  protected readonly copy = REPORT_PICKER_COPY;
  protected readonly isRequirements = computed(() => this.scope() === 'requirements');
  private readonly root = computed(() => this.store.branches()[ROOT_BRANCH]);
  protected readonly label = computed(() =>
    this.isRequirements() ? this.copy.requirementsLabel : this.copy.nodesLabel,
  );
  protected readonly selected = computed(() => this.store.selection(this.scope()));
  protected readonly count = computed(() => selectedCount(this.selected().length));
  protected readonly items = computed(() =>
    this.isRequirements() ? this.store.requirementItems() : this.store.nodeItems(),
  );
  protected readonly status = computed<'loading' | 'error' | 'empty' | 'ready'>(() => {
    if (this.isRequirements()) {
      const state = this.store.requirementsStatus();
      if (state === 'idle' || state === 'loading') return 'loading';
      if (state === 'error') return 'error';
      return this.store.requirements().rows.length === 0 ? 'empty' : 'ready';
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
      ? this.store.requirements().nextCursor !== null
      : !!this.root()?.nextCursor,
  );
  protected readonly rootBusy = computed(() =>
    this.isRequirements() ? this.store.loadingMore() : this.root()?.status === 'loading',
  );
  protected readonly rootFailed = computed(() =>
    this.isRequirements() ? this.store.moreError() : this.root()?.status === 'error',
  );
  protected readonly capped = computed(() =>
    this.isRequirements() ? this.store.requirements().capped : this.root()?.status === 'capped',
  );

  constructor() {
    effect(() => {
      const scope = this.scope();
      if (this.store.projectId()) untracked(() => this.store.ensure(scope));
    });
  }

  protected check({ id, checked }: PickerCheck): void {
    if (this.isRequirements()) this.store.toggleRequirement(id, checked);
    else this.store.toggleNode(id, checked);
    this.changed.emit();
  }

  protected expand(id: string): void {
    if (this.isRequirements()) this.store.expandRequirement(id);
    else this.store.expandNode(id);
  }

  protected clear(): void {
    if (this.selected().length === 0) return;
    this.store.clear(this.scope());
    this.changed.emit();
  }

  protected filter(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.store.setFilter(event.target.value);
  }

  protected loadMore(): void {
    if (this.rootBusy()) return;
    if (this.isRequirements()) void this.store.moreRequirements();
    else void this.store.loadNodes(ROOT_BRANCH);
  }

  protected retryRoot(): void {
    if (this.isRequirements()) void this.store.loadRequirements();
    else void this.store.loadNodes(ROOT_BRANCH);
  }
}
