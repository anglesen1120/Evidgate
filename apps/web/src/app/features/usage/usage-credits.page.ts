import { DOCUMENT, formatDate } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  LOCALE_ID,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';

import { SessionStore } from '../../core/session/session.store';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';
import { ENTRY_ACTIVE } from '../../shell/nav/entry-active';
import {
  captureRefreshFocus,
  releaseRefreshFocus,
  restoreRefreshFocus,
  type RefreshFocusHandoff,
} from '../../shared/a11y/refresh-focus';
import { isAiKindOffered } from '../../shared/ai/run-result-kinds';
import { rfc3339InstantMs } from '../../shared/time/rfc3339-instant';
import { shortDateFormat } from '../../shared/time/short-date-format';
import {
  CreditSummaryComponent,
  type CreditSummaryItem,
} from '../../shared/ui/authoring/credit-summary.component';
import {
  CreditUsageTableComponent,
  type CreditUsageRow,
} from '../../shared/ui/authoring/credit-usage-table.component';
import { RetryAfterComponent } from '../../shared/ui/conflict';
import { PageHeaderComponent } from '../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../shared/ui/page-header/section-header.component';
import { ForbiddenPatternComponent } from '../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../shared/ui/values/ref-name-display';
import { creditActionLabels, usageCreditsCopy } from './usage-credits.copy';
import { UsageCreditsStore } from './usage-credits.store';

@Component({
  selector: 'app-usage-credits-page',
  imports: [
    HlmButton,
    HlmCardImports,
    CreditSummaryComponent,
    CreditUsageTableComponent,
    RetryAfterComponent,
    PageHeaderComponent,
    ShellIconComponent,
    SectionHeaderComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
  ],
  providers: [UsageCreditsStore],
  templateUrl: './usage-credits.page.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)', '[attr.data-usage-phase]': 'store.phase()' },
})
export class UsageCreditsPage {
  protected readonly store = inject(UsageCreditsStore);
  private readonly session = inject(SessionStore);
  private readonly router = inject(Router);
  private readonly locale = inject(LOCALE_ID);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly entryActive = inject(ENTRY_ACTIVE);
  protected readonly copy = usageCreditsCopy();
  private readonly actionLabels = creditActionLabels();
  /** The place a retry from the stale notice may take away, held until the read settles. */
  private staleRetryFocus: RefreshFocusHandoff | null = null;
  private readonly refreshButton = viewChild<ElementRef<HTMLButtonElement>>('refreshButton');
  private readonly refreshWait = viewChild<ElementRef<HTMLElement>>('refreshWait');
  /** Set by a press of Refresh until its read settled and no server wait is left. */
  private refreshOwnedFocus = false;

  protected readonly orgName = computed(() => {
    const name = this.session.currentOrg()?.name;
    return name === undefined ? null : escapeFormatChars(name);
  });

  /** A rate limit or a 503 that named a wait renders the counting retry panel, not a plain notice. */
  protected readonly retryAfterStale = computed(() => {
    const failure = this.store.failure();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });

  protected readonly noAccount = computed(
    () => this.store.view()?.unavailable_reason === 'no_ai_credit_account',
  );
  protected readonly exhausted = computed(() => this.store.view()?.balance_micro === 0);

  private readonly periodDate = computed(() => {
    const start = this.store.view()?.period_start;
    if (start == null) return null;
    const instant = rfc3339InstantMs(`${start}T00:00:00Z`);
    return instant === null
      ? null
      : formatDate(instant, shortDateFormat(this.locale), this.locale, 'UTC');
  });

  protected readonly summary = computed<readonly CreditSummaryItem[]>(() => {
    const view = this.store.view();
    if (view === null) return [];
    const { copy } = this;
    const date = this.periodDate();
    const amount = (id: string, label: string, micro: number | null): CreditSummaryItem => ({
      id,
      label,
      micro,
      text: copy.unavailable,
    });
    return [
      amount('balance', copy.balance, view.balance_micro),
      amount('reserved', copy.reserved, view.reserved_micro),
      amount('spent', copy.spent, view.period_spent_micro),
      { id: 'ceiling', label: copy.ceiling, micro: view.period_cap_micro, text: copy.noCeiling },
      {
        id: 'period',
        label: copy.period,
        micro: null,
        text: date === null ? copy.unavailable : copy.periodValue(date),
      },
    ];
  });

  /** Rebuild, and a kind not offered yet, appear only once they ran; the rest show zero too. */
  protected readonly actionRows = computed<readonly CreditUsageRow[] | null>(() => {
    const usage = this.store.view()?.usage_by_action;
    if (usage == null) return null;
    return usage
      .filter(
        (entry) =>
          entry.calls > 0 ||
          (entry.action !== 'rebuild' && isAiKindOffered(entry.action, this.entryActive)),
      )
      .map((entry) => ({
        id: entry.action,
        label: this.actionLabels[entry.action],
        calls: entry.calls,
        creditsMicro: entry.credits_micro,
        unavailableText: this.copy.actionUnmetered,
      }));
  });

  protected readonly projectRows = computed<readonly CreditUsageRow[] | null>(() => {
    const usage = this.store.view()?.usage;
    if (usage == null) return null;
    const names = new Map(this.session.projects().map((project) => [project.id, project.name]));
    return usage.map((entry) => {
      const name = names.get(entry.project_id);
      return {
        id: entry.project_id,
        label: name === undefined ? entry.project_id : escapeFormatChars(name),
        calls: entry.calls,
        creditsMicro: entry.cost_micro,
        unavailableText: this.copy.projectUnmetered,
      };
    });
  });

  protected readonly actionCaption = computed(() => this.caption(this.copy.byActionTitle));
  protected readonly projectCaption = computed(() => this.caption(this.copy.byProjectTitle));

  constructor() {
    // Leaving the signal graph: a refusal of the read lands on the same page a route guard uses.
    effect(() => {
      if (this.store.failure()?.kind === 'forbidden') {
        void this.router.navigateByUrl('/forbidden', { replaceUrl: true });
      }
    });
    // A recovered read removes the notice that held focus; the page heading takes its place.
    afterRenderEffect({
      write: () => {
        this.store.view();
        this.store.failure();
        const handoff = this.staleRetryFocus;
        if (this.store.loading() || handoff === null) return;
        this.releaseStaleRetryFocus();
        const heading = this.host.nativeElement.querySelector('h1') ?? undefined;
        restoreRefreshFocus(this.document, handoff, 0, heading);
      },
    });
    // A wait disables Refresh, so its focus moves to the sentence that says why and comes back.
    afterRenderEffect(() => {
      const ready = this.store.retryReady();
      const loading = this.store.loading();
      const button = this.refreshButton()?.nativeElement;
      const reason = this.refreshWait()?.nativeElement;
      if (!this.refreshOwnedFocus) return;
      if (!ready) {
        this.moveFocus(reason, button);
      } else if (!loading) {
        this.refreshOwnedFocus = false;
        this.moveFocus(button, reason);
      }
    });
    inject(DestroyRef).onDestroy(() => this.releaseStaleRetryFocus());
  }

  protected refresh(): void {
    this.refreshOwnedFocus = true;
    this.store.refresh();
  }

  /** Focus follows the control only while nothing else has taken it. */
  private moveFocus(target: HTMLElement | undefined, from: HTMLElement | undefined): void {
    const active = this.document.activeElement;
    if (active === null || active === this.document.body || active === from) target?.focus();
  }

  protected retryStale(): void {
    this.releaseStaleRetryFocus();
    this.staleRetryFocus = captureRefreshFocus(this.document, this.host.nativeElement, 0);
    this.store.refresh();
  }

  private releaseStaleRetryFocus(): void {
    if (this.staleRetryFocus === null) return;
    releaseRefreshFocus(this.document, this.staleRetryFocus);
    this.staleRetryFocus = null;
  }

  private caption(title: string): string {
    const date = this.periodDate();
    return date === null ? title : `${title} · ${this.copy.periodValue(date)}`;
  }
}
