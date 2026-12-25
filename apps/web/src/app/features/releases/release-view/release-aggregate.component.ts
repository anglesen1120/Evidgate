import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

import { StatusPillComponent } from '../../../shared/ui/chips';
import { DecisionChipComponent } from '../../../shared/ui/verdict';
import type { AggregateView } from '../data/release-model';
import { RELEASE_COPY } from './release-view-copy';

/**
 * The stored aggregate of one release. A pass chip is drawn only for `passing`: a stored PASS the
 * components do not back says so instead, and a refused read is never worded as "not evaluated".
 */
@Component({
  selector: 'app-release-aggregate',
  imports: [DecisionChipComponent, StatusPillComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'inline-block min-w-0 max-w-full', '[attr.data-aggregate]': 'shown()' },
  template: `
    @let value = aggregate();
    @switch (shown()) {
      @case ('withheld') {
        <app-status-pill [tone]="'neutral'" [label]="copy.noAccess" />
        <span class="sr-only">{{ copy.noAccessHint }}</span>
      }
      @case ('pending') {
        <app-decision-chip [decision]="'pending'" [compact]="compact()" />
      }
      @case ('not-passing') {
        <app-status-pill [tone]="'warning'" [label]="copy.notPassing" />
        <span class="sr-only">{{ copy.notPassingHint }}</span>
      }
      @default {
        @if (value.kind === 'stored') {
          <app-decision-chip [decision]="value.decision" [compact]="compact()" />
        }
      }
    }
  `,
})
export class ReleaseAggregateComponent {
  readonly aggregate = input.required<AggregateView>();
  readonly compact = input(true);
  protected readonly copy = RELEASE_COPY;
  protected readonly shown = computed(() => {
    const value = this.aggregate();
    if (value.kind !== 'stored') return value.kind;
    return value.decision === 'PASS' && !value.passing ? 'not-passing' : value.decision;
  });
}

/** Completeness is never drawn as a success: it is not a verdict. */
@Component({
  selector: 'app-release-completeness',
  imports: [StatusPillComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'inline-block min-w-0 max-w-full' },
  template: `
    @let value = aggregate();
    @if (value.kind === 'stored') {
      <app-status-pill
        [tone]="value.completeness === 'complete' ? 'neutral' : 'warning'"
        [label]="value.completeness === 'complete' ? copy.complete : copy.incomplete"
      />
    } @else {
      <span class="text-muted-foreground">{{
        value.kind === 'withheld' ? copy.noAccess : copy.notEvaluated
      }}</span>
    }
  `,
})
export class ReleaseCompletenessComponent {
  readonly aggregate = input.required<AggregateView>();
  protected readonly copy = RELEASE_COPY;
}
