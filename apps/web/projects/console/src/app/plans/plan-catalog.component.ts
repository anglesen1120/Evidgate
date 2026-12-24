// The newest revision of every plan, with each plan's revision history below the list on request.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  Injector,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmTableImports } from '@evidgate/ui/table';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { CatalogStore } from './catalog.store';
import { HISTORY_TITLE_ID, PlanHistoryComponent } from './plan-history.component';
import { PlanHistoryStore } from './history.store';
import { limitOf } from './plan-limits';
import { planNumbers } from './plan-text';

@Component({
  selector: 'ops-plan-catalog',
  imports: [HlmButton, HlmCardImports, HlmTableImports, PlanHistoryComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  templateUrl: './plan-catalog.component.html',
})
export class PlanCatalogComponent {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  protected readonly store = inject(CatalogStore);
  protected readonly history = inject(PlanHistoryStore);
  private readonly numbers = planNumbers();
  private opener: HTMLElement | null = null;

  protected readonly resultsColumn = $localize`:@@console.plans.column-results:Results per month`;
  protected readonly creditColumn = $localize`:@@console.plans.column-ai-credit:AI credit per month (micro-units)`;
  protected readonly revisionColumn = $localize`:@@console.plans.column-revision:Revision`;

  protected readonly rows = computed(() =>
    this.store.plans().map((plan) => ({
      code: plan.code,
      shownCode: escapeFormatChars(plan.code),
      label: escapeFormatChars(plan.label),
      revision: plan.revision,
      results: this.numbers.amount(limitOf(plan, 'results') ?? 'unavailable'),
      aiCredit: this.numbers.amount(limitOf(plan, 'ai_credit') ?? 'unavailable'),
    })),
  );

  protected historyLabel(code: string): string {
    return $localize`:@@console.plans.history-of:History of ${code}:code:`;
  }

  protected openHistory(code: string, event: Event): void {
    this.opener = event.currentTarget instanceof HTMLElement ? event.currentTarget : null;
    void this.history.open(code);
    this.focusLater(() => this.document.getElementById(HISTORY_TITLE_ID));
  }

  protected closeHistory(): void {
    this.history.close();
    this.focusLater(() => this.opener);
  }

  private focusLater(target: () => HTMLElement | null): void {
    afterNextRender(() => target()?.focus(), { injector: this.injector });
  }
}
