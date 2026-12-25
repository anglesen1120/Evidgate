import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { HlmCard } from '@evidgate/ui/card';

import { InlineFeedbackComponent } from '../../../shared/ui/states';
import type { AggregateView, ReleaseView } from '../data/release-model';
import {
  ReleaseAggregateComponent,
  ReleaseCompletenessComponent,
} from './release-aggregate.component';
import { RELEASE_COPY } from './release-view-copy';
import { reasonText, type DecisionAvailability } from './release-view-facts';

const WITHHELD: AggregateView = { kind: 'withheld' };

/** The release-level facts above the matrix: the stored verdict, coverage and stated warnings. */
@Component({
  selector: 'app-release-summary',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    HlmCard,
    InlineFeedbackComponent,
    ReleaseAggregateComponent,
    ReleaseCompletenessComponent,
  ],
  host: { class: 'grid min-w-0 gap-3' },
  templateUrl: './release-summary.component.html',
})
export class ReleaseSummaryComponent {
  readonly view = input.required<ReleaseView>();
  readonly availability = input.required<DecisionAvailability>();

  protected readonly copy = RELEASE_COPY;
  protected readonly reasonText = reasonText;
  /** Null while the read is running or failed, so no card claims anything about the decision. */
  protected readonly aggregate = computed<AggregateView | null>(
    () => this.view().decision?.aggregate ?? (this.availability() === 'hidden' ? WITHHELD : null),
  );
  protected readonly fallback = computed(() =>
    this.availability() === 'loading' ? this.copy.loadingShort : this.copy.unavailable,
  );
  /** A release with no component claims no coverage. */
  protected readonly boundNote = computed(() => {
    const { components, boundComponents } = this.view();
    if (components.length === 0) return this.copy.emptyTitle;
    const unbound = components.length - boundComponents;
    return unbound === 0 ? this.copy.allBound : this.copy.unbound(unbound);
  });
  protected readonly missing = computed(
    () =>
      this.view().components.filter((c) => !c.labelOnly && c.evaluation?.status === 'missing')
        .length,
  );
  protected readonly labelOnly = computed(
    () =>
      this.view().components.filter((c) => c.labelOnly && c.evaluation?.status !== 'manual').length,
  );
  private readonly served = computed(() => this.view().decision?.reasons ?? []);
  protected readonly mismatch = computed(() => this.served().includes('component_digest_mismatch'));
  protected readonly mixed = computed(() => this.served().includes('mixed_policy_revisions'));
  /** Reasons without a notice of their own, so nothing is said twice. */
  protected readonly reasons = computed(() =>
    this.served().filter(
      (code) => code !== 'component_digest_mismatch' && code !== 'mixed_policy_revisions',
    ),
  );
  protected readonly contradicted = computed(() => {
    const value = this.aggregate();
    return value?.kind === 'stored' && value.contradicted;
  });
}
