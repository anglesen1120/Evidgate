import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { ManualOutcomeCountsDto } from '@evidgate/sdk';
import { MANUAL_RUN_COPY, MANUAL_RUN_STATUSES, MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';

interface CountEntry {
  readonly key: string;
  readonly label: string;
  readonly value: number;
}

/** Cases per latest result, every bucket in words, so no status is told by colour or position. */
@Component({
  selector: 'app-manual-run-counts',
  template: `
    <dl
      class="m-0 min-w-0"
      [class]="
        layout() === 'grid'
          ? 'grid grid-cols-[repeat(auto-fit,minmax(8rem,1fr))] gap-(--eg-space-3)'
          : 'flex flex-wrap gap-x-(--eg-space-4) gap-y-(--eg-space-1)'
      "
    >
      @for (entry of entries(); track entry.key) {
        <div
          class="flex min-w-0"
          [class]="
            layout() === 'grid'
              ? 'flex-col rounded-(--eg-radius-md) border border-border p-(--eg-space-3)'
              : 'items-baseline gap-(--eg-space-1)'
          "
          [attr.data-count]="entry.key"
        >
          <dt class="text-muted-foreground">{{ entry.label }}</dt>
          <dd class="m-0 font-semibold tabular-nums">{{ entry.value }}</dd>
        </div>
      }
    </dl>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class ManualRunCountsComponent {
  readonly counts = input.required<ManualOutcomeCountsDto>();
  readonly layout = input<'inline' | 'grid'>('inline');
  readonly showTotal = input(false);

  protected readonly entries = computed<readonly CountEntry[]>(() => {
    const counts = this.counts();
    const statuses = MANUAL_RUN_STATUSES.map((status) => ({
      key: status,
      label: MANUAL_RUN_STATUS_LABELS[status],
      value: counts[status],
    }));
    return this.showTotal()
      ? [{ key: 'total', label: MANUAL_RUN_COPY.total, value: counts.total }, ...statuses]
      : statuses;
  });
}
