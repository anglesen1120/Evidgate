// The one organization on screen: which approved grants there are, and why one is or is not readable.

import { DOCUMENT, formatDate } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  Injector,
  LOCALE_ID,
} from '@angular/core';
import { Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { shortDateFormat } from '@web/shared/time/short-date-format';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { LoadFailureComponent } from '../settings/load-failure.component';
import { BannerComponent } from '../ui/banner.component';
import { AssignmentChangeComponent } from './assignment-change.component';
import { AssignmentStore } from './assignment.store';

export const ORG_CHOICE_ID = 'assignment-org';
export const REVIEW_ID = 'assignment-review';

/** Enough of an id to tell organizations apart in a list; the whole id is shown once one is open. */
const shortId = (orgId: string): string => `…${escapeFormatChars(orgId.slice(-12))}`;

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

  protected readonly orgChoiceId = ORG_CHOICE_ID;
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
      : $localize`:@@console.plans.assignment-of:Assignment for organization ${shortId(orgId)}:org:`;
  });

  protected readonly orgIds = computed(() => this.store.live().map((grant) => grant.orgId));
  protected readonly orgText = (orgId: string): string => {
    const grant = this.store.live().find((entry) => entry.orgId === orgId);
    if (!grant) return shortId(orgId);
    const format = shortDateFormat(this.locale, true, 'medium');
    const until = formatDate(grant.expiresAt, format, this.locale, 'UTC');
    return $localize`:@@console.plans.org-option:${shortId(orgId)}:org: · support access until ${until}:until: UTC`;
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

  constructor() {
    void this.store.loadGrants();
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
        (
          this.document.getElementById(REVIEW_ID) ?? this.document.getElementById(ORG_CHOICE_ID)
        )?.focus(),
      { injector: this.injector },
    );
  }
}
