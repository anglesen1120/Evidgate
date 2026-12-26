// Tenants and support: the organization directory, what a support grant opens in one organization,
// and the operator's own access requests.

import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  linkedSignal,
  type OnChanges,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { HlmButton } from '@evidgate/ui/button';

import { SessionStore } from '../session/session.store';
import { LoadFailureComponent } from '../settings/load-failure.component';
import { BannerComponent } from '../ui/banner.component';
import { DirectoryStore } from './directory.store';
import { BILLING_WRITE, grantState } from './grant-state';
import { GrantsStore } from './grants.store';
import { OrganizationStore } from './organization.store';
import { isId } from './request-draft';
import { RequestStore } from './request.store';
import { TenantDirectoryComponent } from './tenant-directory.component';
import { TenantOrganizationComponent } from './tenant-organization.component';
import { TenantRequestFormComponent } from './tenant-request-form.component';
import { TenantRequestsComponent } from './tenant-requests.component';

@Component({
  selector: 'ops-tenants-page',
  imports: [
    AbsoluteTimeComponent,
    BannerComponent,
    HlmButton,
    LoadFailureComponent,
    LoadingPatternComponent,
    PageHeaderComponent,
    TenantDirectoryComponent,
    TenantOrganizationComponent,
    TenantRequestFormComponent,
    TenantRequestsComponent,
  ],
  providers: [DirectoryStore, GrantsStore, RequestStore, OrganizationStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './tenants.page.html',
})
export class TenantsPage implements OnChanges {
  private readonly router = inject(Router);
  protected readonly directory = inject(DirectoryStore);
  protected readonly grants = inject(GrantsStore);
  protected readonly request = inject(RequestStore);
  private readonly organization = inject(OrganizationStore);
  private readonly session = inject(SessionStore);
  private readonly document = inject(DOCUMENT);
  private readonly form = viewChild(TenantRequestFormComponent);
  private readonly directoryView = viewChild(TenantDirectoryComponent);
  private readonly organizationView = viewChild(TenantOrganizationComponent);
  private readonly requests = viewChild(TenantRequestsComponent);
  /** The filed notice held the focus; a decision read in the background removes it. */
  protected noticeFocused = false;
  /** Set by the Plans screen's link, until something here holds the focus. */
  private arriving = false;
  private retried = false;
  /** A new draft gets a new form, so nothing the old one marked or showed carries over. */
  protected readonly forms = computed(() => [{ id: this.request.generation() }]);

  /** The organization named by the path; nothing else of this screen is in the URL. */
  readonly orgId = input<string>();

  protected readonly title = $localize`:@@console.tenants.title:Tenants and support`;
  protected readonly description = $localize`:@@console.tenants.description:The directory holds only organization ids, status and whether a sign-up made them. Anything inside an organization needs a support grant approved by that organization’s administrator.`;
  protected readonly filedHeading = $localize`:@@console.tenants.filed-title:Request filed`;
  protected readonly badIdHeading = $localize`:@@console.tenants.bad-id-title:Not an organization id`;

  protected readonly badId = computed(() => {
    const id = this.orgId();
    return id !== undefined && !isId(id);
  });
  /** Latched: a later retry of one list must not take the form, and what was typed, away. */
  protected readonly ready = linkedSignal<boolean, boolean>({
    source: () =>
      (this.directory.rows() !== null || this.directory.error() !== null) &&
      (this.grants.rows() !== null || this.grants.error() !== null),
    computation: (answered, previous) => answered || (previous?.value ?? false),
  });
  /** Neither list could be read: there is nothing to show around the failure. */
  protected readonly failure = computed(() =>
    this.directory.rows() === null && this.grants.rows() === null ? this.grants.error() : null,
  );

  /** The notice of a filed request, only while that request still waits for a decision. */
  protected readonly filed = computed(() => {
    const filed = this.request.filed();
    if (filed === null) return null;
    this.grants.clock();
    const grant = this.grants.rows()?.find((row) => row.id === filed.id);
    if (grant === undefined) return filed;
    const state = grantState(grant, (instant) => this.session.msUntil(instant));
    return state === 'requested' ? filed : null;
  });

  /** Nothing to open: the directory says so, and no panel asks to choose from it. */
  protected readonly noOrganizations = computed(
    () => this.directory.rows()?.length === 0 && this.directory.earlier().length === 0,
  );

  constructor() {
    // Router state rather than the address: the Plans screen says which scope it lacks.
    if (this.router.currentNavigation()?.extras.state?.['supportScope'] === BILLING_WRITE) {
      this.request.preset(BILLING_WRITE);
      this.arriving = true;
    }
    void this.directory.first();
    void this.grants.load();
    afterRenderEffect(() => {
      if (this.filed() !== null || !this.noticeFocused) return;
      this.noticeFocused = false;
      if (this.document.activeElement !== this.document.body) return;
      if (!this.organizationView()?.focus()) this.requests()?.focus();
    });
    // The link that led here is gone. An open organization's heading takes the focus itself.
    afterRenderEffect(() => {
      const form = this.form();
      if (!this.arriving || !form) return;
      this.arriving = false;
      if (this.orgId() === undefined) form.focusHeading();
    });
    afterRenderEffect(() => {
      const view = this.directoryView();
      if (!this.retried || this.failure() !== null || !view) return;
      this.retried = false;
      view.focus();
    });
  }

  ngOnChanges(): void {
    const id = this.orgId();
    this.organization.open(id !== undefined && isId(id) ? id.toLowerCase() : null);
  }

  protected reload(): void {
    this.retried = true;
    void this.directory.retry();
    void this.grants.load();
  }

  protected checkAgain(): void {
    void this.grants.check();
  }

  protected askUsage(orgId: string): void {
    // The form is edited, not replaced: scopes become usage:read alone, reason and expiry stay.
    this.request.askUsage(orgId);
    this.form()?.focus();
  }

  protected backToSettings(): void {
    void this.router.navigateByUrl('/settings');
  }
}
