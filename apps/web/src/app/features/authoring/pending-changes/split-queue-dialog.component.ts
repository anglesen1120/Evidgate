import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  input,
  linkedSignal,
  output,
  signal,
  viewChildren,
  type OnInit,
} from '@angular/core';
import type { ManualCaseListItemDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import type { ApiError } from '../../../core/http/api-error';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { reasonProblem } from '../authoring-reason';
import { codePoints, PRIORITIES } from '../editor/editor.model';
import { PENDING_COPY } from './pending-changes.copy';
import type { PendingSplit } from './pending-changes.intent';
import { PendingChangesStore } from './pending-changes.store';
import { QUEUE_REASON_FIELD, QueueDialogComponent } from './queue-dialog.component';

const MIN_ITEMS = 2;
const MAX_ITEMS = 20;
const TITLE_LIMIT = 500;
const DESCRIPTION_LIMIT = 4000;

type Priority = (typeof PRIORITIES)[number]['value'];
interface NewItem {
  readonly key: number;
  readonly title: string;
  readonly description: string;
  readonly priority: Priority | '';
}

function blank(key: number): NewItem {
  return { key, title: '', description: '', priority: '' };
}

@Component({
  selector: 'app-split-queue-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    HlmButton,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    FieldFeedbackComponent,
    QueueDialogComponent,
  ],
  templateUrl: './split-queue-dialog.component.html',
})
export class SplitQueueDialogComponent implements OnInit {
  private readonly store = inject(PendingChangesStore);
  private readonly abort = new AbortController();
  readonly projectId = input.required<string>();
  readonly itemId = input.required<string>();
  readonly reason = input.required<string>();
  readonly busy = input(false);
  readonly failure = input<ApiError | null>(null);
  readonly done = input(false);
  readonly reasonChange = output<string>();
  readonly queued = output<PendingSplit>();
  readonly dismissed = output<void>();
  protected readonly copy = PENDING_COPY;
  protected readonly maxItems = MAX_ITEMS;
  protected readonly minItems = MIN_ITEMS;
  protected readonly priorities = [
    {
      value: '' as const,
      label: $localize`:@@authoring.pending-changes.priority-unset:Not set`,
    },
    ...PRIORITIES,
  ];
  protected readonly priorityLabel = (value: string): string =>
    this.priorities.find((priority) => priority.value === value)?.label ?? value;
  private readonly titles = viewChildren<ElementRef<HTMLInputElement>>('title');
  private nextKey = MIN_ITEMS;
  protected readonly items = signal<readonly NewItem[]>([blank(0), blank(1)]);
  protected readonly cases = signal<readonly ManualCaseListItemDto[]>([]);
  protected readonly casesState = signal<'loading' | 'ready' | 'partial' | 'failed'>('loading');
  /** Case id to the key of the new item it moves to; an unlisted case goes to the first one. */
  private readonly moves = signal<ReadonlyMap<string, number>>(new Map());
  protected readonly targets = computed(() =>
    this.items().map((item, index) => ({
      index,
      label: `${PENDING_COPY.newItemLabel} ${index + 1}${item.title ? `: ${item.title}` : ''}`,
    })),
  );
  protected readonly targetLabel = (index: number): string => this.targets()[index]?.label ?? '';
  protected readonly feedback = linkedSignal({
    source: () =>
      this.items()
        .map((item) => item.key)
        .join(),
    computation: () =>
      createFormFeedback([
        ...this.items().flatMap((item, index) => this.itemFields(item.key, index + 1)),
        {
          id: QUEUE_REASON_FIELD,
          label: $localize`:@@authoring.review-context.reason:Change reason`,
          describedBy: `${QUEUE_REASON_FIELD}-count`,
          error: () => reasonProblem(this.reason(), false),
        },
      ]),
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this.abort.abort());
  }

  ngOnInit(): void {
    void this.loadCases();
  }

  protected async loadCases(): Promise<void> {
    this.casesState.set('loading');
    try {
      const page = await this.store.itemCases(this.projectId(), this.itemId(), this.abort.signal);
      this.cases.set(page.items.filter((entry) => entry.state !== 'retired'));
      this.casesState.set(page.next_cursor === null ? 'ready' : 'partial');
    } catch {
      this.casesState.set('failed');
    }
  }

  private itemFields(key: number, position: number) {
    const value = () => this.items().find((item) => item.key === key) ?? blank(key);
    return [
      {
        id: `split-title-${key}`,
        label: $localize`:@@authoring.pending-changes.split-title:Title of new item ${position}:position:`,
        error: () => {
          const title = value().title;
          if (!title.trim())
            return $localize`:@@authoring.pending-changes.split-title-required:Enter a title.`;
          return codePoints(title, TITLE_LIMIT) > TITLE_LIMIT
            ? $localize`:@@authoring.pending-changes.split-title-long:Use no more than 500 characters for the title.`
            : null;
        },
      },
      {
        id: `split-description-${key}`,
        label: $localize`:@@authoring.pending-changes.split-description:Description of new item ${position}:position: (optional)`,
        error: () =>
          codePoints(value().description, DESCRIPTION_LIMIT) > DESCRIPTION_LIMIT
            ? $localize`:@@authoring.pending-changes.split-description-long:Use no more than 4,000 characters for the description.`
            : null,
      },
    ];
  }

  protected field(id: string) {
    return this.feedback().fields.find((field) => field.id === id);
  }

  protected edit(key: number, patch: Partial<NewItem>): void {
    this.items.update((items) =>
      items.map((item) => (item.key === key ? { ...item, ...patch } : item)),
    );
  }

  protected add(): void {
    if (this.items().length < MAX_ITEMS)
      this.items.update((items) => [...items, blank(this.nextKey++)]);
  }

  protected remove(key: number): void {
    const items = this.items();
    if (items.length <= MIN_ITEMS) return;
    // The pressed button leaves with its item, so focus moves to a title that stays.
    const at = items.findIndex((item) => item.key === key);
    this.titles()[at === 0 ? 1 : at - 1]?.nativeElement.focus();
    this.items.set(items.filter((item) => item.key !== key));
  }

  protected targetOf(caseId: string): number {
    const key = this.moves().get(caseId);
    return Math.max(
      0,
      this.items().findIndex((item) => item.key === key),
    );
  }

  protected move(caseId: string, index: number): void {
    const item = this.items()[index];
    if (item) this.moves.update((moves) => new Map(moves).set(caseId, item.key));
  }

  protected send(): void {
    const moves = this.cases()
      .map((entry) => ({ caseId: entry.case_id, itemIndex: this.targetOf(entry.case_id) }))
      .filter((move) => move.itemIndex > 0);
    this.queued.emit({
      items: this.items().map(({ title, description, priority }) => ({
        title,
        ...(description.trim() ? { description } : {}),
        ...(priority ? { priority } : {}),
      })),
      moves,
    });
  }
}
