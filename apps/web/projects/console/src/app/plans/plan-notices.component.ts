// What the last publish did: the outcome, the refusal, or the newer revision beside the typed values.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { SignInAgainComponent } from '../session/sign-in-again.component';
import { BannerComponent } from '../ui/banner.component';
import { CatalogStore } from './catalog.store';
import { limitOf } from './plan-limits';
import { planNumbers } from './plan-text';

@Component({
  selector: 'ops-plan-notices',
  imports: [BannerComponent, HlmButton, SignInAgainComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  templateUrl: './plan-notices.component.html',
})
export class PlanNoticesComponent {
  protected readonly store = inject(CatalogStore);
  private readonly numbers = planNumbers();

  protected readonly usedCurrentHeading = $localize`:@@console.notice.used-current-title:The form shows the current values`;
  protected readonly keptHeading = $localize`:@@console.notice.kept-title:Your values are still in the form`;
  protected readonly conflictHeading = $localize`:@@console.conflict.title:Someone else published a newer revision`;
  protected readonly yoursLabel = $localize`:@@console.conflict.yours:Yours (not saved)`;
  protected readonly currentLabel = $localize`:@@console.conflict.current:Current on the server`;

  protected readonly published = computed(() => {
    const notice = this.store.notice();
    if (notice?.kind !== 'published') return null;
    const code = escapeFormatChars(notice.code);
    const revision = notice.revision;
    return notice.created
      ? {
          heading: $localize`:@@console.plans.created-title:New plan published`,
          body: $localize`:@@console.plans.created-body:${code}:code: revision ${revision}:revision: is in the catalog. No organization is assigned to it yet.`,
        }
      : {
          heading: $localize`:@@console.plans.published-title:Revision published`,
          body: $localize`:@@console.plans.published-body:${code}:code: revision ${revision}:revision: is in the catalog. An organization keeps the revision it has until you assign this one.`,
        };
  });

  protected readonly rows = computed(() => {
    const draft = this.store.draft();
    const current = this.store.base();
    if (!current) return [];
    const { amount } = this.numbers;
    return [
      {
        label: $localize`:@@console.plans.field-label:Plan name`,
        yours: escapeFormatChars(draft.label),
        current: escapeFormatChars(current.label),
      },
      {
        label: $localize`:@@console.plans.field-results:Results per month`,
        yours: amount(Number(draft.results)),
        current: amount(limitOf(current, 'results') ?? 'unavailable'),
      },
      {
        label: $localize`:@@console.plans.field-ai-credit:AI credit ceiling per month (micro-units)`,
        yours: amount(Number(draft.aiCredit)),
        current: amount(limitOf(current, 'ai_credit') ?? 'unavailable'),
      },
    ];
  });
}
