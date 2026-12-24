// Every revision of one plan. A row shows all a revision holds, so there is nothing more to open.

import { ChangeDetectionStrategy, Component, computed, inject, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmTableImports } from '@evidgate/ui/table';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { ActorComponent } from '../settings/actor.component';
import { PlanHistoryStore } from './history.store';
import { limitOf } from './plan-limits';
import { planNumbers } from './plan-text';

export const HISTORY_TITLE_ID = 'plan-history-title';

@Component({
  selector: 'ops-plan-history',
  imports: [AbsoluteTimeComponent, ActorComponent, HlmButton, HlmCardImports, HlmTableImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './plan-history.component.html',
})
export class PlanHistoryComponent {
  protected readonly store = inject(PlanHistoryStore);
  private readonly numbers = planNumbers();
  readonly closed = output<void>();
  protected readonly titleId = HISTORY_TITLE_ID;

  protected readonly heading = computed(() => {
    const code = escapeFormatChars(this.store.code() ?? '');
    return $localize`:@@console.plans.history-title:Revision history of ${code}:code:`;
  });
  protected readonly rows = computed(() =>
    this.store.items().map((plan) => ({
      id: plan.id,
      revision: plan.revision,
      publishedAt: plan.publishedAt,
      publishedBy: plan.publishedBy,
      label: escapeFormatChars(plan.label),
      results: this.numbers.amount(limitOf(plan, 'results') ?? 'unavailable'),
      aiCredit: this.numbers.amount(limitOf(plan, 'ai_credit') ?? 'unavailable'),
    })),
  );
  protected readonly shownCount = computed(() => {
    const count = this.store.items().length;
    if (!this.store.loaded()) {
      return this.store.loading() ? $localize`:@@console.history.loading:Loading…` : '';
    }
    return count === 1
      ? $localize`:@@console.history.shown-one:Showing 1 revision`
      : $localize`:@@console.history.shown:Showing ${count}:count: revisions`;
  });
}
