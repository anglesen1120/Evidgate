// One report beside what Evidgate counted: the verdict, the counts, the recorded differences and the
// counted test cases. Differences are stated for the report, because no case is stored with them.

import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { ReportComparison } from '@evidgate/sdk';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { HlmTableImports } from '@evidgate/ui/table';

import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { DataTableComponent, type DataTableColumn } from '../../../shared/ui/data-table';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import {
  COMPARE_COPY,
  COUNT_LABELS,
  countLabel,
  discrepancyText,
  reasonText,
  verdictOf,
} from './report-compare.copy';
import { countRows, isRefused } from './report-compare.match';
import type { ComparisonCase, ComparisonState } from './report-compare.state';

@Component({
  selector: 'app-report-comparison',
  imports: [
    RouterLink,
    HlmAlertImports,
    HlmButton,
    HlmCard,
    HlmCardTitle,
    HlmTableImports,
    DataTableComponent,
    InlineFeedbackComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './report-comparison.component.html',
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class ReportComparisonComponent {
  private readonly document = inject(DOCUMENT);
  private readonly catalogOpen = inject(ENTRY_ACTIVE)('catalog');

  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();
  /** The first page's answer: the report's counts and codes. */
  readonly body = input.required<ReportComparison>();
  /** The cases read so far and their paging. */
  readonly state = input.required<ComparisonState>();
  readonly waiting = input(false);
  readonly loadMore = output<void>();

  protected readonly copy = COMPARE_COPY;
  protected readonly countLabels = COUNT_LABELS;
  protected readonly subsectionSize = 'subsection' as const;
  protected readonly display = escapeFormatChars;

  protected readonly refused = computed(() => isRefused(this.body()));
  protected readonly counts = computed(() =>
    countRows(this.body()).map((row) => ({
      ...row,
      agreement:
        row.declared === null
          ? COMPARE_COPY.unconfirmed
          : row.declared === row.observed
            ? COMPARE_COPY.same
            : COMPARE_COPY.different,
    })),
  );
  /** Every code the answer names, with the stored count where the server sent one. */
  protected readonly differences = computed(() => {
    const { discrepancies, discrepancy_counts } = this.body();
    const counted = new Map(discrepancy_counts.map((entry) => [entry.code, entry.count]));
    return [...new Set([...discrepancies, ...counted.keys()])].map((code) => {
      const count = counted.get(code);
      return {
        code,
        count: count === undefined ? null : countLabel(count),
        text: discrepancyText(code) ?? COMPARE_COPY.unknownCode,
      };
    });
  });
  protected readonly reason = computed(() => {
    const reason = this.body().reason;
    return reason === null ? null : { word: reason, text: reasonText(reason) };
  });
  protected readonly verdict = computed(() => verdictOf(this.body()));
  /** The project's unmapped list; `null` while the build serves no catalog screens. */
  protected readonly mappingsLink = computed(() =>
    this.catalogOpen && this.differences().some((entry) => entry.code === 'unmapped_case')
      ? ['/orgs', this.orgId(), 'projects', this.projectId(), 'catalog', 'mappings']
      : null,
  );
  protected readonly caseId = (row: ComparisonCase) => row.case_ref;
  protected readonly columns: readonly DataTableColumn<ComparisonCase>[] = [
    {
      id: 'case',
      header: COMPARE_COPY.caseColumn,
      role: 'identity',
      kind: 'identifier',
      cell: (row) => escapeFormatChars(row.case_ref),
    },
    {
      id: 'status',
      header: COMPARE_COPY.statusColumn,
      role: 'text',
      priority: 'primary',
      cell: (row) =>
        row.declared_status === null
          ? COMPARE_COPY.noStatus
          : escapeFormatChars(row.declared_status),
    },
    {
      id: 'events',
      header: COMPARE_COPY.eventsColumn,
      width: { min: '16ch', preferred: '18ch' },
      role: 'number',
      cell: (row) => row.observed_events,
    },
    {
      id: 'note',
      header: COMPARE_COPY.noteColumn,
      width: { min: '18ch', preferred: '28ch' },
      role: 'text',
      cell: (row) => (row.observed_events > 1 ? COMPARE_COPY.repeated : COMPARE_COPY.noNote),
    },
  ];

  private readonly casesHeading = viewChild<ElementRef<HTMLElement>>('casesHeading');
  private pageRequested = false;

  constructor() {
    // The last page removes the button that asked for it; keep the visitor at the list.
    afterRenderEffect(() => {
      const { loadingMore, nextCursor } = this.state();
      if (!this.pageRequested || loadingMore) return;
      this.pageRequested = false;
      const active = this.document.activeElement;
      const heading = this.casesHeading()?.nativeElement;
      // Focus that fell to a container holding the list was lost, not moved by the visitor.
      if (nextCursor === null && heading && (active === null || active.contains(heading))) {
        heading.focus();
      }
    });
  }

  protected requestMore(): void {
    if (this.state().loadingMore || this.waiting()) return;
    this.pageRequested = true;
    this.loadMore.emit();
  }
}
