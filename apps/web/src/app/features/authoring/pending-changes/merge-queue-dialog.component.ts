import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  linkedSignal,
  output,
  signal,
  type OnInit,
} from '@angular/core';
import type { ChecklistItemDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmLabel } from '@evidgate/ui/label';
import type { ApiError } from '../../../core/http/api-error';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { reasonProblem } from '../authoring-reason';
import { PENDING_COPY } from './pending-changes.copy';
import { PendingChangesStore } from './pending-changes.store';
import { QUEUE_REASON_FIELD, QueueDialogComponent } from './queue-dialog.component';

const MIN_SOURCES = 2;
const MAX_SOURCES = 50;

export interface PendingMerge {
  readonly survivorId: string;
  readonly sourceIds: readonly string[];
}

@Component({
  selector: 'app-merge-queue-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmButton, HlmCheckbox, HlmLabel, FieldFeedbackComponent, QueueDialogComponent],
  template: `
    <app-queue-dialog
      [title]="copy.mergeAction"
      [action]="copy.mergeAction"
      [feedback]="feedback"
      [reason]="reason()"
      [busy]="busy()"
      [failure]="failure()"
      [done]="done()"
      (reasonChange)="reasonChange.emit($event)"
      (submitted)="send()"
      (dismissed)="dismissed.emit()"
    >
      @if (feedback.fields[0]; as field) {
        <fieldset
          [id]="field.id"
          tabindex="-1"
          data-queue-first
          class="m-0 grid min-w-0 gap-(--eg-space-1) border-0 p-0"
          [attr.aria-describedby]="field.describedBy()"
        >
          <legend class="mb-(--eg-space-2) text-base font-semibold">{{ field.label }}</legend>
          @for (option of options(); track option.id; let index = $index) {
            <div class="flex min-h-(--eg-control-touch) min-w-0 items-center gap-(--eg-space-3)">
              <hlm-checkbox
                [inputId]="'merge-item-' + index"
                [checked]="chosenIds().has(option.id)"
                [disabled]="option.id === itemId() || busy()"
                (checkedChange)="toggle(option.id)"
              />
              <label
                hlmLabel
                [for]="'merge-item-' + index"
                class="grid min-w-0 gap-0 wrap-anywhere"
              >
                <bdi>{{ option.title }}</bdi>
                <span class="text-xs font-normal text-muted-foreground">{{ option.id }}</span>
              </label>
            </div>
          }
          <app-field-feedback [field]="field" />
          <p class="m-0 text-sm text-muted-foreground" role="status">
            {{ loading() ? loadingLabel : '' }}
          </p>
          @if (loadFailed()) {
            <p class="m-0 text-sm" i18n="@@authoring.pending-changes.merge-items-failed">
              The checklist items could not be loaded.
            </p>
          }
          @if (cursor() !== null || loadFailed()) {
            <button
              hlmBtn
              [variant]="'outline'"
              type="button"
              class="min-h-(--eg-control-touch) w-fit"
              data-merge-more
              [disabled]="loading()"
              (click)="load()"
              i18n="@@authoring.pending-changes.merge-load-more"
            >
              Load more items
            </button>
          }
        </fieldset>
      }
      <fieldset class="m-0 grid min-w-0 gap-(--eg-space-1) border-0 p-0" data-merge-survivor>
        <legend class="mb-(--eg-space-2) text-base font-semibold">{{ copy.survivorLabel }}</legend>
        <p
          class="m-0 text-sm text-muted-foreground"
          i18n="@@authoring.pending-changes.survivor-help"
        >
          The other merged items are removed and their cases move to this one.
        </p>
        @for (option of chosen(); track option.id) {
          <label class="flex min-h-(--eg-control-touch) min-w-0 items-center gap-(--eg-space-3)">
            <input
              type="radio"
              name="merge-survivor"
              class="size-4 shrink-0 accent-primary"
              [value]="option.id"
              [checked]="survivorId() === option.id"
              [disabled]="busy()"
              (change)="survivor.set(option.id)"
            />
            <bdi class="min-w-0 wrap-anywhere">{{ option.title }}</bdi>
          </label>
        }
      </fieldset>
    </app-queue-dialog>
  `,
})
export class MergeQueueDialogComponent implements OnInit {
  private readonly store = inject(PendingChangesStore);
  private readonly abort = new AbortController();
  readonly projectId = input.required<string>();
  readonly itemId = input.required<string>();
  readonly reason = input.required<string>();
  readonly busy = input(false);
  readonly failure = input<ApiError | null>(null);
  readonly done = input(false);
  readonly reasonChange = output<string>();
  readonly queued = output<PendingMerge>();
  readonly dismissed = output<void>();
  protected readonly copy = PENDING_COPY;
  protected readonly loadingLabel = $localize`:@@authoring.pending-changes.merge-loading:Loading checklist items…`;
  private readonly loaded = signal<readonly ChecklistItemDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly loadFailed = signal(false);
  private readonly picked = signal<ReadonlySet<string>>(new Set());
  private readonly unnamed = $localize`:@@authoring.pending-changes.merge-current-item:Item under review`;
  /** The item under review comes first and is always part of the merge. */
  protected readonly options = computed(() => {
    const current = this.itemId();
    const items = this.loaded();
    const title =
      items.find((item) => item.item_id === current)?.title ??
      this.store.targetTitles()[current] ??
      this.unnamed;
    return [
      { id: current, title },
      ...items
        .filter((item) => item.item_id !== current && item.state !== 'retired')
        .map((item) => ({ id: item.item_id, title: item.title })),
    ];
  });
  protected readonly chosenIds = computed(() => new Set([this.itemId(), ...this.picked()]));
  protected readonly chosen = computed(() =>
    this.options().filter((option) => this.chosenIds().has(option.id)),
  );
  protected readonly survivor = linkedSignal(() => this.itemId());
  protected readonly survivorId = computed(() =>
    this.chosenIds().has(this.survivor()) ? this.survivor() : this.itemId(),
  );
  protected readonly feedback = createFormFeedback([
    {
      id: 'merge-items',
      label: $localize`:@@authoring.pending-changes.merge-items:Items to merge (2 to 50)`,
      error: () => {
        const count = this.chosenIds().size;
        if (count < MIN_SOURCES)
          return $localize`:@@authoring.pending-changes.merge-too-few:Choose at least one other item to merge.`;
        return count > MAX_SOURCES
          ? $localize`:@@authoring.pending-changes.merge-too-many:Merge no more than 50 items at once.`
          : null;
      },
    },
    {
      id: QUEUE_REASON_FIELD,
      label: $localize`:@@authoring.review-context.reason:Change reason`,
      describedBy: `${QUEUE_REASON_FIELD}-count`,
      error: () => reasonProblem(this.reason(), false),
    },
  ]);

  constructor() {
    inject(DestroyRef).onDestroy(() => this.abort.abort());
  }

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    if (this.loading()) return;
    this.loading.set(true);
    this.loadFailed.set(false);
    try {
      const page = await this.store.checklistPage(
        this.projectId(),
        this.abort.signal,
        this.cursor() ?? undefined,
      );
      this.loaded.update((items) => [...items, ...page.items]);
      this.cursor.set(page.next_cursor);
    } catch {
      this.loadFailed.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  protected toggle(id: string): void {
    this.picked.update((current) => {
      const next = new Set(current);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }

  protected send(): void {
    this.queued.emit({ survivorId: this.survivorId(), sourceIds: [...this.chosenIds()] });
  }
}
