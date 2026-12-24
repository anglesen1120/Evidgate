// The operator's own requests and grants, and giving one back before it runs out.

import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  output,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';

import type { SupportGrant } from '../plans/plan-wire';
import { SessionStore } from '../session/session.store';
import { LoadFailureComponent } from '../settings/load-failure.component';
import { shortOrgId } from '../shell/support-access';
import { BannerComponent, type BannerTone } from '../ui/banner.component';
import { grantState } from './grant-state';
import { type GrantNotice, GrantsStore } from './grants.store';

interface NoticeText {
  readonly tone: BannerTone;
  readonly heading: string;
  readonly body: string;
}

@Component({
  selector: 'ops-tenant-requests',
  imports: [
    AbsoluteTimeComponent,
    BannerComponent,
    HlmButton,
    HlmCardImports,
    LoadFailureComponent,
    LoadingPatternComponent,
    RouterLink,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './tenant-requests.component.html',
})
export class TenantRequestsComponent {
  private readonly document = inject(DOCUMENT);
  private readonly session = inject(SessionStore);
  protected readonly store = inject(GrantsStore);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');

  /** Leaving a screen the account may not read. */
  readonly back = output<void>();

  /** The row whose button was last focused; a decision read in the background can remove it. */
  protected focusedRow: string | null = null;

  protected readonly rows = computed(() => {
    this.store.clock();
    return (this.store.rows() ?? []).map((grant) => this.row(grant));
  });
  protected readonly notice = computed(() => {
    const notice = this.store.notice();
    return notice === null ? null : { ...notice, ...describe(notice) };
  });

  /** Focuses the list's heading, for something elsewhere that left the screen. */
  focus(): void {
    this.heading()?.nativeElement.focus();
  }

  constructor() {
    afterRenderEffect(() => {
      const rows = this.rows();
      const focused = this.focusedRow;
      if (focused === null || rows.some((row) => row.id === focused && row.action !== null)) return;
      this.focusedRow = null;
      if (this.document.activeElement === this.document.body) this.focus();
    });
  }

  private row(grant: SupportGrant) {
    const state = grantState(grant, (instant) => this.session.msUntil(instant));
    const org = shortOrgId(grant.orgId);
    const action =
      state === 'requested'
        ? {
            text: $localize`:@@console.tenants.withdraw:Withdraw`,
            busy: $localize`:@@console.tenants.withdrawing:Withdrawing…`,
            label: $localize`:@@console.tenants.withdraw-label:Withdraw the request for organization ending ${org}:org:`,
          }
        : state === 'approved'
          ? {
              text: $localize`:@@console.tenants.relinquish:Relinquish`,
              busy: $localize`:@@console.tenants.relinquishing:Relinquishing…`,
              label: $localize`:@@console.tenants.relinquish-label:Relinquish access to organization ending ${org}:org:`,
            }
          : null;
    return {
      id: grant.id,
      grant,
      org,
      orgId: grant.orgId,
      openLabel: $localize`:@@console.tenants.open-row:Open organization ending ${org}:org:`,
      scopes: grant.scopes.map(escapeFormatChars),
      state: escapeFormatChars(state ?? grant.state),
      ends: state === 'revoked' ? null : grant.expiresAt,
      action,
    };
  }
}

function describe({ kind, orgId }: GrantNotice): NoticeText {
  const org = shortOrgId(orgId);
  switch (kind) {
    case 'withdrawn':
      return {
        tone: 'success',
        heading: $localize`:@@console.tenants.withdrawn-title:Request withdrawn`,
        body: $localize`:@@console.tenants.withdrawn-body:The request for organization ${org}:org: can no longer be approved.`,
      };
    case 'ended':
      return {
        tone: 'success',
        heading: $localize`:@@console.tenants.relinquished-title:Access relinquished`,
        body: $localize`:@@console.tenants.relinquished-body:Your support access to organization ${org}:org: has ended.`,
      };
    case 'expired':
      return {
        tone: 'info',
        heading: $localize`:@@console.tenants.already-expired-title:The grant had already expired`,
        body: $localize`:@@console.tenants.already-expired-body:There was nothing left to end for organization ${org}:org:.`,
      };
    case 'unknown':
      return {
        tone: 'destructive',
        heading: $localize`:@@console.tenants.unknown-title:No such request`,
        body: $localize`:@@console.tenants.unknown-body:The server has no such request for this account. The list was read again.`,
      };
    case 'refused':
      return {
        tone: 'destructive',
        heading: $localize`:@@console.tenants.give-refused-title:Nothing was changed`,
        body: $localize`:@@console.tenants.give-refused-body:The server did not accept the command. The list was read again.`,
      };
    case 'unconfirmed':
      return {
        tone: 'destructive',
        heading: $localize`:@@console.tenants.give-unconfirmed-title:The server did not confirm`,
        body: $localize`:@@console.tenants.give-unconfirmed-body:The grant may or may not have ended. The list was read again: check it before trying again.`,
      };
  }
}
