// What the last publish did: the outcome, the refusal, or the newer revision beside the typed values.

import { DOCUMENT } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  Injector,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { SignInAgainComponent } from '../session/sign-in-again.component';
import { BannerComponent } from '../ui/banner.component';
import { CatalogStore } from './catalog.store';
import { limitOf } from './plan-limits';
import { planNumbers } from './plan-text';
import { PUBLISH_TITLE_ID } from './publish-plan.component';

const REFUSED = {
  heading: $localize`:@@console.conflict.title:Someone else published a newer revision`,
  body: $localize`:@@console.conflict.body:Your change was not saved. The values below were read again from the server.`,
  caption: $localize`:@@console.conflict.caption:Your unsaved values compared with the current values`,
  yours: $localize`:@@console.conflict.yours:Yours (not saved)`,
};

/** The publish may have been saved and then replaced, so nothing here says it was not. */
const UNANSWERED: typeof REFUSED = {
  heading: $localize`:@@console.conflict.title-unanswered:The server holds a newer revision`,
  body: $localize`:@@console.conflict.body-unanswered:The values in the form are not the current ones. The values below were read again from the server.`,
  caption: $localize`:@@console.conflict.caption-unanswered:Your values compared with the current values`,
  yours: $localize`:@@console.conflict.yours-unanswered:Yours (in the form)`,
};

@Component({
  selector: 'ops-plan-notices',
  imports: [BannerComponent, HlmButton, SignInAgainComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  templateUrl: './plan-notices.component.html',
})
export class PlanNoticesComponent {
  protected readonly store = inject(CatalogStore);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly numbers = planNumbers();

  protected readonly usedCurrentHeading = $localize`:@@console.notice.used-current-title:The form shows the current values`;
  protected readonly keptHeading = $localize`:@@console.notice.kept-title:Your values are still in the form`;
  protected readonly heldHeading = $localize`:@@console.plans.held-title:The server already holds these values`;
  protected readonly currentLabel = $localize`:@@console.conflict.current:Current on the server`;
  protected readonly copy = computed(() =>
    this.store.conflict() === 'unanswered' ? UNANSWERED : REFUSED,
  );
  protected readonly failureHeading = computed(() =>
    this.store.unread() === 'unanswered'
      ? $localize`:@@console.plans.unconfirmed-title:The publish is not confirmed`
      : $localize`:@@console.plans.not-published-title:The plan was not published`,
  );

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
    // An emptied field holds no number, which is not the number zero.
    const typed = (value: string): string => (value.trim() === '' ? '—' : amount(Number(value)));
    return [
      {
        label: $localize`:@@console.plans.field-label:Plan name`,
        yours: escapeFormatChars(draft.label),
        current: escapeFormatChars(current.label),
      },
      {
        label: $localize`:@@console.plans.field-results:Results per month`,
        yours: typed(draft.results),
        current: amount(limitOf(current, 'results') ?? 'unavailable'),
      },
      {
        label: $localize`:@@console.plans.field-ai-credit:AI credit ceiling per month (micro-units)`,
        yours: typed(draft.aiCredit),
        current: amount(limitOf(current, 'ai_credit') ?? 'unavailable'),
      },
    ];
  });

  /** The button leaves with its banner; when no other banner takes the focus, the form's title does. */
  protected async readAgain(): Promise<void> {
    await this.store.reread();
    if (this.store.failure() || this.store.conflict() || this.store.notice()) return;
    afterNextRender(() => this.document.getElementById(PUBLISH_TITLE_ID)?.focus(), {
      injector: this.injector,
    });
  }
}
