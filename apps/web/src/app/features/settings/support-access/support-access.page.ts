import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  linkedSignal,
  viewChild,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { map, of, startWith, timer } from 'rxjs';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { SessionStore } from '../../../core/session/session.store';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { clampTimerDelay } from '../../../shared/time/timer-delay';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import {
  DesktopMutationDirective,
  DesktopRequiredNoticeComponent,
} from '../../../shared/ui/narrow';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import {
  allowsAction,
  GRANT_STATES,
  RELOAD_REQUESTS,
  type SupportAction,
} from './support-access.copy';
import { SupportAccessStore } from './support-access.store';
import { SupportGrantDialogComponent, type DecisionClosed } from './support-grant-dialog.component';
import { SupportGrantFactsComponent } from './support-grant-facts.component';

@Component({
  selector: 'app-support-access-page',
  imports: [
    AbsoluteTimeComponent,
    DataTablePagerComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    HlmButton,
    HlmCardImports,
    InlineFeedbackComponent,
    PageHeaderComponent,
    RequestStateComponent,
    SectionHeaderComponent,
    StatusPillComponent,
    SupportGrantDialogComponent,
    SupportGrantFactsComponent,
  ],
  providers: [SupportAccessStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-4 wrap-anywhere',
    '[attr.data-support-phase]': 'store.phase()',
  },
  templateUrl: './support-access.page.html',
})
export class SupportAccessPage {
  protected readonly session = inject(SessionStore);
  protected readonly store = inject(SupportAccessStore);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  // The route says whether this page owns the h1 or is a Settings tab under the shell's h1.
  protected readonly ownsPageHeading =
    inject(ActivatedRoute, { optional: true })?.snapshot.data['pageHeadingLevel'] === 1;
  protected readonly states = GRANT_STATES;
  protected readonly allowsAction = allowsAction;
  protected readonly canDecide = computed(() => this.session.has('support:approve'));
  protected readonly decidable = computed(() =>
    this.store.rows().some((grant) => allowsAction(grant, 'revoke')),
  );
  protected readonly announced = linkedSignal<string | null, SupportAction | null>({
    source: this.store.orgId,
    computation: () => null,
  });
  protected readonly retryReady = rxResource({
    params: () => this.store.loadError(),
    stream: ({ params }) =>
      params?.retryAfterSeconds && params.retryAfterSeconds > 0
        ? timer(clampTimerDelay(params.retryAfterSeconds * 1000)).pipe(
            map(() => true),
            startWith(false),
          )
        : of(true),
  });
  private readonly list = viewChild.required<ElementRef<HTMLElement>>('list');
  protected readonly copy = {
    title: $localize`:@@settings.support.title:Support access`,
    description: $localize`:@@settings.support.intro:Review and control when Evidgate support can access this organization.`,
    loading: $localize`:@@settings.support.loading:Loading support requests…`,
    empty: $localize`:@@settings.support.empty:No support requests`,
    emptyDescription: $localize`:@@settings.support.empty-description:Evidgate support has not asked for access to this organization.`,
    stale: $localize`:@@settings.support.refresh-failed:The list could not be refreshed. What you see may be out of date.`,
    reload: RELOAD_REQUESTS,
    approved: $localize`:@@settings.support.approved-message:Support access approved.`,
    revoked: $localize`:@@settings.support.revoked-message:Support access revoked.`,
  };

  /** The card stays in the list after a decision, so focus lands on it when its button is gone. */
  protected restoreFocus({ grantId, opener }: DecisionClosed): void {
    if (opener?.isConnected) {
      opener.focus();
      return;
    }
    const cards = this.host.nativeElement.querySelectorAll<HTMLElement>('[data-support-grant]');
    const card = Array.from(cards).find((item) => item.dataset['supportGrant'] === grantId);
    (card ?? this.list().nativeElement).focus();
  }
}
