// The open organization: what its support grant is worth now, and the panels that grant covers.

import { DOCUMENT, formatDate, NgTemplateOutlet } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  LOCALE_ID,
  output,
  viewChild,
} from '@angular/core';
import { rfc3339InstantMs } from '@web/shared/time/rfc3339-instant';
import { shortDateFormat } from '@web/shared/time/short-date-format';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { CopyableIdentifierComponent } from '@web/shared/ui/values/copyable-identifier.component';
import { ExactNumberFormatter } from '@web/shared/ui/values/exact-number';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';

import { LoadFailureComponent } from '../settings/load-failure.component';
import { shortOrgId } from '../shell/support-access';
import { BannerComponent } from '../ui/banner.component';
import { GrantsStore } from './grants.store';
import { OrganizationStore } from './organization.store';
import type { UsageMetric } from './tenant-wire';

@Component({
  selector: 'ops-tenant-organization',
  imports: [
    BannerComponent,
    NgTemplateOutlet,
    CopyableIdentifierComponent,
    HlmButton,
    HlmCardImports,
    LoadFailureComponent,
    LoadingPatternComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './tenant-organization.component.html',
})
export class TenantOrganizationComponent {
  private readonly locale = inject(LOCALE_ID);
  private readonly document = inject(DOCUMENT);
  protected readonly store = inject(OrganizationStore);
  protected readonly grants = inject(GrantsStore);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');

  /** The organization the operator wants usage access for. */
  readonly usageRequested = output<string>();
  /** Leaving a screen the account may not read. */
  readonly back = output<void>();

  private readonly numbers = new ExactNumberFormatter(this.locale);
  private focusedOrg: string | null = null;
  /** The waiting banner's button held the focus; a decision read in the background removes it. */
  protected checkFocused = false;

  protected readonly idLabel = $localize`:@@console.tenants.column-id:Organization id`;
  protected readonly refusedHeading = $localize`:@@console.tenants.no-grant-title:Support grant required`;
  protected readonly pendingHeading = $localize`:@@console.tenants.pending-title:Waiting for the administrator`;
  protected readonly endedHeading = $localize`:@@console.tenants.ended-title:The support grant ended`;
  protected readonly projectsTitle = $localize`:@@console.tenants.projects-title:Projects covered by the grant`;
  protected readonly usageTitle = $localize`:@@console.tenants.usage-title:Organization-wide usage`;

  protected readonly shortId = computed(() => shortOrgId(this.store.orgId() ?? ''));
  protected readonly badge = computed(() => {
    const until = this.store.until();
    if (until === null) return null;
    const format = shortDateFormat(this.locale, true);
    const time = formatDate(until, format, this.locale, 'UTC');
    return $localize`:@@console.tenants.access-until:Support access until ${time}:until: UTC`;
  });
  protected readonly projects = computed(() => {
    const panel = this.store.projects();
    if (panel.status !== 'ready') return [];
    return panel.value.map(({ id, name, status }) => ({
      id,
      name: escapeFormatChars(name),
      status: escapeFormatChars(status),
    }));
  });
  protected readonly metrics = computed(() => {
    const panel = this.store.usage();
    if (panel.status !== 'ready') return [];
    return panel.value.metrics.map((line) => ({
      metric: escapeFormatChars(line.metric),
      text: this.describe(line),
    }));
  });
  protected readonly period = computed(() => {
    const panel = this.store.usage();
    return panel.status === 'ready' ? escapeFormatChars(panel.value.period) : '';
  });

  constructor() {
    // Opening another organization removes what had focus, so its heading takes it.
    afterRenderEffect(() => {
      const orgId = this.store.orgId();
      const heading = this.heading()?.nativeElement;
      // Back at the list, so opening the same one again is an opening.
      if (orgId === null) this.focusedOrg = null;
      if (orgId === null || !heading || orgId === this.focusedOrg) return;
      this.focusedOrg = orgId;
      heading.focus();
    });
    afterRenderEffect(() => {
      if (this.store.view() === 'pending' || !this.checkFocused) return;
      this.checkFocused = false;
      if (this.document.activeElement === this.document.body) this.focus();
    });
  }

  /** Focuses the open organization's heading; `false` when none is open. */
  focus(): boolean {
    const heading = this.heading()?.nativeElement;
    heading?.focus();
    return heading !== undefined;
  }

  protected checkAgain(): void {
    this.checkFocused = true;
    void this.grants.check();
  }

  private describe(line: UsageMetric): string {
    if (line.used === null) {
      return $localize`:@@console.tenants.unavailable:Unavailable (not zero)`;
    }
    const used = this.numbers.format(line.used) ?? '';
    const limit = line.limit === null ? null : (this.numbers.format(line.limit) ?? '');
    let amount =
      limit === null
        ? $localize`:@@console.tenants.used-no-limit:${used}:used: · no limit`
        : $localize`:@@console.tenants.used-of:${used}:used: of ${limit}:limit:`;
    if (line.planLimits) {
      amount += ` · ${$localize`:@@console.tenants.plan-ceiling:plan ceiling`}`;
    }
    return `${amount} · ${this.warning(line)}`;
  }

  private warning({ warnedAt, blockedAt }: UsageMetric): string {
    const day = (instant: string): string => {
      const at = rfc3339InstantMs(instant);
      return at === null ? '' : formatDate(at, shortDateFormat(this.locale), this.locale, 'UTC');
    };
    if (blockedAt !== null) {
      return $localize`:@@console.tenants.blocked:blocked ${day(blockedAt)}:date:`;
    }
    return warnedAt === null
      ? $localize`:@@console.tenants.no-warning:no warning`
      : $localize`:@@console.tenants.warned:warned ${day(warnedAt)}:date:`;
  }
}
