import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  linkedSignal,
  output,
  TemplateRef,
  untracked,
  viewChild,
} from '@angular/core';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { DataTableComponent } from '../../../../shared/ui/data-table/data-table.component';
import { DataTablePagerComponent } from '../../../../shared/ui/data-table/data-table-pager.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../../shared/ui/data-table/data-table-column';
import { CopyValueButtonComponent } from '../../../../shared/ui/values/copy-value-button.component';
import { DataTableValueComponent } from '../../../../shared/ui/data-table/data-table-value.component';
import { NumberValueComponent } from '../../../../shared/ui/values/number-value.component';

import { StatusPillComponent } from '../../../../shared/ui/chips/status-pill.component';
import { EmptyPatternComponent } from '../../../../shared/ui/states/empty-pattern.component';
import { ErrorPatternComponent } from '../../../../shared/ui/states/error-pattern.component';
import { LoadingPatternComponent } from '../../../../shared/ui/states/loading-pattern.component';
import { escapeFormatChars } from '../../../../shared/ui/values/ref-name-display';
import { producerAnchorId } from '../../../../shared/run/run-evidence-anchors';
import { RUN_DETAIL_NOT_PROVIDED, runValueLabel } from '../../../../shared/run/run-value-label';
import type { ProducerSlot, ProducerStatus } from './producer-slots';

export interface ProducerPaging {
  readonly size: number;
  readonly index: number;
}

@Component({
  selector: 'app-producer-status-table',
  imports: [
    HlmCard,
    HlmCardTitle,
    DataTableComponent,
    DataTablePagerComponent,
    CopyValueButtonComponent,
    DataTableValueComponent,
    NumberValueComponent,
    StatusPillComponent,
    EmptyPatternComponent,
    ErrorPatternComponent,
    LoadingPatternComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './producer-status-table.component.html',
  host: { class: 'block min-w-0 max-w-full text-foreground wrap-anywhere' },
})
export class ProducerStatusTableComponent {
  readonly slots = input<readonly ProducerSlot[] | null>(null);
  readonly status = input<ProducerStatus>('ready');
  readonly runAfterCancelEvents = input<number | null>(null);
  readonly targetAnchor = input<string | null>(null);
  readonly paging = input<ProducerPaging | null>(null);
  readonly pagingChange = output<ProducerPaging>();
  protected readonly sectionSize = 'section' as const;
  protected readonly rowId = (slot: ProducerSlot) => slot.producerId;
  private readonly producerCell =
    viewChild.required<TemplateRef<DataTableCellContext<ProducerSlot>>>('producerCell');
  private readonly identityCell =
    viewChild.required<TemplateRef<DataTableCellContext<ProducerSlot>>>('identityCell');
  private readonly finalizeCell =
    viewChild.required<TemplateRef<DataTableCellContext<ProducerSlot>>>('finalizeCell');
  private readonly sequenceCell =
    viewChild.required<TemplateRef<DataTableCellContext<ProducerSlot>>>('sequenceCell');
  private readonly countCell =
    viewChild.required<TemplateRef<DataTableCellContext<ProducerSlot>>>('countCell');
  private readonly eventsCell =
    viewChild.required<TemplateRef<DataTableCellContext<ProducerSlot>>>('eventsCell');

  protected readonly pageSize = linkedSignal(() => this.paging()?.size ?? 20);
  protected readonly pageCount = computed(() =>
    Math.max(1, Math.ceil((this.slots()?.length ?? 0) / this.pageSize())),
  );
  protected readonly pageIndex = linkedSignal<
    { anchor: string | null; slots: readonly ProducerSlot[] | null; size: number },
    number
  >({
    source: () => ({
      anchor: this.targetAnchor(),
      slots: this.slots(),
      size: this.pageSize(),
    }),
    computation: ({ anchor, slots, size }, previous) => {
      if (
        anchor !== null &&
        (previous === undefined ||
          previous.source.anchor !== anchor ||
          previous.source.slots === null)
      ) {
        const index =
          slots?.findIndex((slot) => producerAnchorId(slot.producerId) === anchor) ?? -1;
        if (index >= 0) return Math.floor(index / size);
        return 0;
      }
      if (previous === undefined) {
        const lastPage = Math.max(0, Math.ceil((slots?.length ?? 0) / size) - 1);
        return Math.min(
          untracked(() => this.paging()?.index ?? 0),
          lastPage,
        );
      }
      if (previous.source.size !== size || previous.source.anchor !== anchor) {
        return 0;
      }
      const priorSlots = previous.source.slots;
      if (
        slots !== priorSlots &&
        (slots === null ||
          priorSlots === null ||
          slots.length !== priorSlots.length ||
          slots.some((slot, index) => slot.producerId !== priorSlots[index]?.producerId))
      ) {
        return 0;
      }
      const lastPage = Math.max(0, Math.ceil((slots?.length ?? 0) / size) - 1);
      return Math.min(previous.value, lastPage);
    },
  });
  protected readonly pageSlots = computed(() => {
    const slots = this.slots() ?? [];
    const start = this.pageIndex() * this.pageSize();
    return slots.slice(start, start + this.pageSize());
  });

  protected readonly producerAnchorId = producerAnchorId;
  protected readonly display = escapeFormatChars;
  protected readonly valueLabel = runValueLabel;
  protected readonly copy = {
    notProvided: RUN_DETAIL_NOT_PROVIDED,
    title: $localize`:@@runs.detail.producers.title:Producers`,
    loading: $localize`:@@runs.detail.producers.loading:Loading producers`,
    empty: $localize`:@@runs.detail.producers.empty:No declared producers`,
    emptyDescription: $localize`:@@runs.detail.producers.empty-description:This run declares no producer slots. This is not a collection result.`,
    producer: $localize`:@@runs.detail.producers.producer:Producer slot`,
    identity: $localize`:@@runs.detail.producers.identity:Bound identity state`,
    finalize: $localize`:@@runs.detail.producers.finalize:Finalize status`,
    lastSequence: $localize`:@@runs.detail.producers.last-sequence:Last sequence`,
    count: $localize`:@@runs.detail.producers.count:Count / expected`,
    expectedUnset: $localize`:@@runs.detail.producers.expected-unset:Expected unset`,
    mismatch: $localize`:@@runs.detail.producers.mismatch:Count does not match expected`,
    mismatchShort: $localize`:@@runs.detail.producers.count-mismatch-short:Mismatch`,
    events: $localize`:@@runs.detail.producers.events:Informational events`,
    noEvents: $localize`:@@runs.detail.producers.no-events:No informational events`,
    staleEpoch: $localize`:@@runs.detail.producers.stale-epoch-short:Stale epoch`,
    afterCancel: $localize`:@@runs.detail.producers.after-cancel-short:After cancel`,
    eventNote: $localize`:@@runs.detail.producers.event-note:After-cancel event counts are informational only; a stale-epoch event on a closed shard makes the evidence incomplete.`,
  };
  protected readonly columns = computed<readonly DataTableColumn<ProducerSlot>[]>(() => [
    {
      id: 'producer',
      header: this.copy.producer,
      cell: this.rowId,
      role: 'identity',
      kind: 'identifier',
      priority: 'primary',
      overflow: 'truncate',
      width: {
        min: 'calc(12ch + 2 * var(--eg-space-4))',
        preferred: '1%',
        max: 'calc(24ch + 2 * var(--eg-space-4))',
      },
      cellTemplate: this.producerCell(),
    },
    {
      id: 'identity',
      header: this.copy.identity,
      cell: (slot) => slot.identityState ?? '',
      role: 'status',
      priority: 'primary',
      overflow: 'wrap',
      width: {
        min: 'calc(16ch + 2 * var(--eg-space-4))',
        preferred: '1%',
        max: 'calc(24ch + 2 * var(--eg-space-4))',
      },
      cellTemplate: this.identityCell(),
    },
    {
      id: 'finalize',
      header: this.copy.finalize,
      cell: (slot) => slot.finalizeStatus ?? '',
      role: 'status',
      priority: 'primary',
      overflow: 'wrap',
      width: {
        min: 'calc(16ch + 2 * var(--eg-space-4))',
        preferred: '1%',
        max: 'calc(24ch + 2 * var(--eg-space-4))',
      },
      cellTemplate: this.finalizeCell(),
    },
    {
      id: 'sequence',
      header: this.copy.lastSequence,
      cell: (slot) => slot.lastSequence ?? '',
      role: 'number',
      priority: 'secondary',
      overflow: 'wrap',
      width: { min: '14ch', preferred: '1%' },
      cellTemplate: this.sequenceCell(),
    },
    {
      id: 'count',
      header: this.copy.count,
      cell: (slot) => slot.count ?? '',
      role: 'number',
      priority: 'secondary',
      overflow: 'wrap',
      width: { min: 'calc(18ch + 2 * var(--eg-space-4))', preferred: '1%' },
      cellTemplate: this.countCell(),
    },
    {
      id: 'events',
      header: this.copy.events,
      cell: () => '',
      role: 'text',
      priority: 'secondary',
      overflow: 'wrap',
      width: { min: 'calc(18ch + 2 * var(--eg-space-4))', preferred: 'auto' },
      cellTemplate: this.eventsCell(),
    },
  ]);

  protected movePage(delta: number): void {
    this.pageIndex.update((page) => Math.max(0, Math.min(page + delta, this.pageCount() - 1)));
    this.emitPaging();
  }

  protected changePageSize(size: number): void {
    if (![20, 50, 100].includes(size) || size === this.pageSize()) return;
    this.pageSize.set(size);
    this.emitPaging();
  }

  private emitPaging(): void {
    this.pagingChange.emit({ size: this.pageSize(), index: this.pageIndex() });
  }

  protected openCountLabel(count: number): string {
    return $localize`:@@runs.detail.producers.open-count:${count}:count: served, expected count not set yet`;
  }

  protected staleEpochLabel(count: number): string {
    return count === 1
      ? $localize`:@@runs.detail.producers.stale-epoch-one:1 stale-epoch event`
      : $localize`:@@runs.detail.producers.stale-epoch:${count}:count: stale-epoch events`;
  }

  protected afterCancelLabel(count: number): string {
    return count === 1
      ? $localize`:@@runs.detail.producers.after-cancel-one:1 after-cancel event`
      : $localize`:@@runs.detail.producers.after-cancel:${count}:count: after-cancel events`;
  }

  protected runAfterCancelLabel(count: number): string {
    return count === 1
      ? $localize`:@@runs.detail.producers.run-after-cancel-one:1 after-cancel event for this run`
      : $localize`:@@runs.detail.producers.run-after-cancel:${count}:count: after-cancel events for this run`;
  }
}
