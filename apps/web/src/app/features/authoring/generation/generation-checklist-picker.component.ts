import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  linkedSignal,
  output,
  resource,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmCheckbox } from '@evidgate/ui/checkbox';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { GenerationFlowStore } from './generation-flow.store';
import { MAX_TEST_CASE_ITEMS, MIN_TEST_CASE_ITEMS } from './generation-models';

const PAGE_SIZE = 20;

/** Chooses 1-10 applied checklist items for a test-case estimate; the page confirms it. */
@Component({
  selector: 'app-generation-checklist-picker',
  imports: [DataTablePagerComponent, HlmButton, HlmCardImports, HlmCheckbox, RequestStateComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './generation-checklist-picker.component.html',
})
export class GenerationChecklistPickerComponent {
  private readonly data = inject(AuthoringGenerationDataService);
  protected readonly flow = inject(GenerationFlowStore);
  /** Without a run of its own, the card heads the step and takes the focus. */
  readonly stageHeading = input(true);
  readonly estimateRequested = output<void>();

  protected readonly max = MAX_TEST_CASE_ITEMS;
  protected readonly items = resource({
    params: () => this.flow.projectId() ?? undefined,
    loader: ({ params, abortSignal }) =>
      this.data.listChecklistItems(params, { state: 'active' }, abortSignal),
  });
  protected readonly failure = computed<ApiError | null>(() => {
    const error = this.items.error();
    return isApiRequestError(error) ? error.error : null;
  });
  protected readonly wait = createRetryAfterWait();
  protected readonly status = computed<'loading' | 'ready' | 'error'>(() => {
    if (this.items.error()) return 'error';
    return this.items.hasValue() ? 'ready' : 'loading';
  });
  private readonly all = computed(() => (this.items.hasValue() ? this.items.value().items : []));
  protected readonly total = computed(() => this.all().length);
  protected readonly incomplete = computed(
    () => this.items.hasValue() && !this.items.value().complete,
  );
  protected readonly page = linkedSignal({ source: this.all, computation: () => 1 });
  protected readonly pageSize = PAGE_SIZE;
  protected readonly rows = computed(() => {
    const start = (this.page() - 1) * PAGE_SIZE;
    return this.all().slice(start, start + PAGE_SIZE);
  });
  protected readonly selected = computed(() => new Set(this.flow.selectedItemIds()));
  protected readonly count = computed(() => this.flow.selectedItemIds().length);
  protected readonly full = computed(() => this.count() >= MAX_TEST_CASE_ITEMS);
  protected readonly canRequest = computed(
    () => this.count() >= MIN_TEST_CASE_ITEMS && !this.flow.submitting(),
  );

  constructor() {
    effect((onCleanup) => {
      const failure = this.failure();
      if (failure) this.wait.start(failure.retryAfterSeconds);
      else this.wait.clear();
      onCleanup(() => this.wait.clear());
    });
  }

  protected toggle(itemId: string): void {
    if (this.flow.outputKind() !== 'test_case') this.flow.setOutputKind('test_case');
    this.flow.toggleItem(itemId);
  }

  protected clear(): void {
    for (const id of this.flow.selectedItemIds()) this.flow.toggleItem(id);
  }

  protected request(): void {
    if (!this.canRequest()) return;
    if (this.flow.outputKind() !== 'test_case') this.flow.setOutputKind('test_case');
    this.estimateRequested.emit();
  }
}
