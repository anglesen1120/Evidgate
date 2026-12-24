// The one organization on screen: which approved grants there are, and why one is or is not readable.

import { DOCUMENT, formatDate } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  LOCALE_ID,
  viewChild,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { shortDateFormat } from '@web/shared/time/short-date-format';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { LoadFailureComponent } from '../settings/load-failure.component';
import { shortOrgId } from '../shell/support-access';
import { BannerComponent, type BannerTone } from '../ui/banner.component';
import { AssignmentChangeComponent } from './assignment-change.component';
import { AssignmentStore, type LateOutcome } from './assignment.store';

export const ORG_CHOICE_ID = 'assignment-org';
export const REVIEW_ID = 'assignment-review';
export const READ_ID = 'assignment-read';

/** How a change that outlived its organization on screen is reported. */
function lateText({ result, orgId, code, revision }: LateOutcome): {
  readonly tone: BannerTone;
  readonly heading: string;
  readonly body: string;
} {
  const org = escapeFormatChars(orgId);
  const plan = $localize`:@@console.plans.revision-name:${escapeFormatChars(code)}:code: · revision ${revision}:revision:`;
  switch (result) {
    case 'assigned':
      return {
        tone: 'success',
        heading: $localize`:@@console.plans.late-assigned-title:The plan was assigned`,
        body: $localize`:@@console.plans.late-assigned:The support grant ended while the change was being sent. Organization ${org}:org: was assigned ${plan}:plan:.`,
      };
    case 'not-assigned':
      return {
        tone: 'warning',
        heading: $localize`:@@console.plans.late-refused-title:The plan was not assigned`,
        body: $localize`:@@console.plans.late-refused:The support grant ended while the change was being sent. Organization ${org}:org: was not assigned ${plan}:plan:.`,
      };
    case 'unknown':
      return {
        tone: 'destructive',
        heading: $localize`:@@console.plans.late-unknown-title:The assignment was not confirmed`,
        body: $localize`:@@console.plans.late-unknown:The support grant ended before the change was confirmed. Organization ${org}:org: may or may not have been assigned ${plan}:plan:. Read its assignment under a new support grant before trying again.`,
      };
  }
}

@Component({
  selector: 'ops-assignment-card',
  imports: [
    AssignmentChangeComponent,
    BannerComponent,
    HlmButton,
    HlmCardImports,
    HlmLabel,
    HlmSelectImports,
    LoadFailureComponent,
    ReauthDialogComponent,
    RouterLink,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './assignment-card.component.html',
})
export class AssignmentCardComponent {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly locale = inject(LOCALE_ID);
  private readonly router = inject(Router);
  protected readonly store = inject(AssignmentStore);
  private readonly title = viewChild.required<ElementRef<HTMLElement>>('title');

  protected readonly orgChoiceId = ORG_CHOICE_ID;
  protected readonly readId = READ_ID;
  protected readonly late = computed(() => {
    const outcome = this.store.outcome();
    return outcome === null ? null : lateText(outcome);
  });
  protected readonly orgListLabel = $localize`:@@console.plans.org-list:Organizations with approved support access`;
  protected readonly orgPlaceholder = $localize`:@@console.plans.org-placeholder:Choose an organization`;
  protected readonly endedHeading = $localize`:@@console.plans.ended-title:The support grant ended`;
  protected readonly noGrantHeading = $localize`:@@console.plans.no-grant-title:Choose an organization with approved support access`;
  protected readonly grantsContext = $localize`:@@console.plans.grants-failed:Your support grants could not be read`;
  protected readonly readContext = $localize`:@@console.plans.read-failed:The assignment could not be read`;

  protected readonly heading = computed(() => {
    const orgId = this.store.orgId();
    return orgId === null
      ? $localize`:@@console.plans.assignment-title:One organization's plan`
      : $localize`:@@console.plans.assignment-of:Assignment for organization ${shortOrgId(orgId)}:org:`;
  });

  protected readonly orgIds = computed(() => this.store.live().map((grant) => grant.orgId));
  protected readonly orgText = (orgId: string): string => {
    const grant = this.store.live().find((entry) => entry.orgId === orgId);
    if (!grant) return shortOrgId(orgId);
    const format = shortDateFormat(this.locale, true, 'medium');
    const until = formatDate(grant.expiresAt, format, this.locale, 'UTC');
    return $localize`:@@console.plans.org-option:${shortOrgId(orgId)}:org: · support access until ${until}:until: UTC`;
  };
  protected readonly shownId = computed(() => escapeFormatChars(this.store.orgId() ?? ''));
  protected readonly readRequestId = computed(() => {
    const id = this.store.readError()?.requestId;
    return id == null ? null : escapeFormatChars(id);
  });
  protected readonly endedBody = computed(() => {
    const orgId = escapeFormatChars(this.store.ended() ?? '');
    return $localize`:@@console.plans.ended-body:It expired or was revoked, or does not include billing. The data of organization ${orgId}:org: has been cleared from this screen.`;
  });

  /** Where a support grant is asked for: without one, or when the server refuses the read. */
  protected readonly offersTenants = computed(() => {
    const none = this.store.grants().status === 'ready' && this.store.live().length === 0;
    return none || this.store.ended() !== null || this.store.readError()?.kind === 'forbidden';
  });
  protected readonly tenantsLink = computed(() => {
    const orgId = this.store.orgId() ?? this.store.ended();
    return orgId === null ? ['/tenants'] : ['/tenants', orgId];
  });

  constructor() {
    void this.store.loadGrants();
  }

  /** The button that asks for the read leaves with it; the card's title outlasts it. */
  protected reread(): void {
    this.title().nativeElement.focus();
    void this.store.reread();
  }

  protected backToSettings(): void {
    void this.router.navigateByUrl('/settings');
  }

  protected select(value: unknown): void {
    if (typeof value === 'string') void this.store.select(value);
  }

  protected closeReauth(): void {
    this.store.closeReauth();
    afterNextRender(
      () =>
        [REVIEW_ID, READ_ID, ORG_CHOICE_ID]
          .map((id) => this.document.getElementById(id))
          .find((element) => element !== null)
          ?.focus(),
      { injector: this.injector },
    );
  }
}
