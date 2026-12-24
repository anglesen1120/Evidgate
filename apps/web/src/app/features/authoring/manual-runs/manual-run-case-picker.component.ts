import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import type { ManualCaseListItemDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { CASE_TABLE_COPY } from '../authoring-case-table.copy';
import { CASE_SELECT_MAX, type Load } from './manual-run.model';
import { MANUAL_RUN_CASE_COPY, MANUAL_RUN_COPY, manualRunSelected } from './manual-runs.copy';

/** Approved cases to choose from; the chosen ids are the owner's and outlive search and paging. */
@Component({
  selector: 'app-manual-run-case-picker',
  imports: [
    HlmButton,
    HlmCheckbox,
    HlmInput,
    HlmLabel,
    InlineFeedbackComponent,
    RequestStateComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
  template: `
    <div class="grid min-w-0 gap-(--eg-space-2)">
      <label hlmLabel for="manual-run-case-search">{{ copy.search }}</label>
      <input
        hlmInput
        id="manual-run-case-search"
        type="search"
        autocomplete="off"
        class="min-h-(--eg-control-touch) w-full"
        [value]="query()"
        (input)="search($event)"
        (keydown.enter)="$event.preventDefault()"
      />
    </div>
    <div class="flex min-w-0 flex-wrap items-center justify-between gap-(--eg-space-3)">
      <p class="m-0 text-sm font-medium" data-selected-count>{{ count() }}</p>
      <div class="flex flex-wrap items-center gap-(--eg-space-2)">
        <button
          hlmBtn
          type="button"
          data-select-shown
          [variant]="'outline'"
          class="min-h-(--eg-control-touch)"
          [attr.aria-disabled]="locked() || items().length === 0 || full()"
          (click)="selectAllShown()"
        >
          {{ copy.selectShown }}
        </button>
        <button
          hlmBtn
          type="button"
          data-clear
          [variant]="'ghost'"
          class="min-h-(--eg-control-touch)"
          [attr.aria-disabled]="locked() || selected().length === 0"
          (click)="clearAll()"
        >
          {{ copy.clear }}
        </button>
      </div>
    </div>
    @if (status() === 'error') {
      <app-inline-feedback
        data-case-error
        [tone]="'destructive'"
        [title]="copy.failed"
        [description]="error() ?? undefined"
        [actionLabel]="retryLabel"
        (action)="retry.emit()"
      />
    }
    @if (items().length > 0) {
      <ul
        class="m-0 grid min-w-0 list-none gap-(--eg-space-1) p-0"
        [attr.aria-label]="copy.label"
        [attr.aria-busy]="busy()"
      >
        @for (item of items(); track item.case_id) {
          <li class="min-w-0">
            <label
              class="flex min-h-(--eg-control-touch) min-w-0 items-center gap-(--eg-space-3)"
              [for]="'manual-run-case-' + item.case_id"
            >
              <hlm-checkbox
                [inputId]="'manual-run-case-' + item.case_id"
                [checked]="chosen().has(item.case_id)"
                [disabled]="locked() || (full() && !chosen().has(item.case_id))"
                (checkedChange)="toggled.emit({ id: item.case_id, on: $event })"
              />
              <span class="flex min-w-0 flex-1 flex-wrap items-baseline gap-x-(--eg-space-2)">
                <span class="font-mono text-sm text-muted-foreground">{{ item.code }}</span>
                <bdi class="min-w-0 wrap-anywhere">{{ escape(item.title) }}</bdi>
                <span class="text-xs text-muted-foreground">{{ priority[item.priority] }}</span>
              </span>
            </label>
          </li>
        }
      </ul>
    } @else if (status() === 'ready') {
      <p class="m-0 text-sm" data-empty>{{ copy.empty }}</p>
    } @else if (status() !== 'error') {
      <app-request-state [status]="'loading'" [loadingLabel]="copy.loading" />
    }
    @if (hasMore()) {
      <button
        hlmBtn
        type="button"
        data-load-more
        [variant]="'outline'"
        class="min-h-(--eg-control-touch) w-fit"
        [attr.aria-disabled]="busy()"
        (click)="more()"
      >
        {{ copy.loadMore }}
      </button>
    }
  `,
})
export class ManualRunCasePickerComponent {
  readonly items = input.required<readonly ManualCaseListItemDto[]>();
  readonly selected = input.required<readonly string[]>();
  readonly status = input.required<Load>();
  readonly hasMore = input(false);
  readonly busy = input(false);
  /** A create is in flight: the chosen cases cannot change until it is answered. */
  readonly locked = input(false);
  readonly query = input('');
  /** The server's message for a failed read. */
  readonly error = input<string | null>(null);

  readonly queryChange = output<string>();
  readonly toggled = output<{ readonly id: string; readonly on: boolean }>();
  readonly selectShown = output<void>();
  readonly clear = output<void>();
  readonly loadMore = output<void>();
  readonly retry = output<void>();

  protected readonly copy = MANUAL_RUN_CASE_COPY;
  protected readonly retryLabel = MANUAL_RUN_COPY.retry;
  protected readonly priority = CASE_TABLE_COPY;
  protected readonly escape = escapeFormatChars;
  protected readonly chosen = computed(() => new Set(this.selected()));
  protected readonly full = computed(() => this.selected().length >= CASE_SELECT_MAX);
  protected readonly count = computed(() =>
    manualRunSelected(this.selected().length, CASE_SELECT_MAX),
  );

  protected search(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.queryChange.emit(event.target.value);
  }

  protected selectAllShown(): void {
    if (!this.locked() && this.items().length > 0 && !this.full()) this.selectShown.emit();
  }

  protected clearAll(): void {
    if (!this.locked() && this.selected().length > 0) this.clear.emit();
  }

  protected more(): void {
    if (!this.busy()) this.loadMore.emit();
  }
}
