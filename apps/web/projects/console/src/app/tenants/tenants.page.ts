// Tenants and support: the organization directory, what a support grant opens in one organization,
// and the operator's own access requests.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  Injector,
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

import { LoadFailureComponent } from '../settings/load-failure.component';
import { BannerComponent } from '../ui/banner.component';
import { DirectoryStore } from './directory.store';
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
  private readonly injector = inject(Injector);
  protected readonly directory = inject(DirectoryStore);
  protected readonly grants = inject(GrantsStore);
  protected readonly request = inject(RequestStore);
  private readonly organization = inject(OrganizationStore);
  private readonly form = viewChild(TenantRequestFormComponent);
  /** A new draft gets a new form, so nothing the old one marked or showed carries over. */
  protected readonly forms = computed(() => [{ id: this.request.generation() }]);

  /** The organization named by the path; nothing else of this screen is in the URL. */
  readonly orgId = input<string>();

  protected readonly title = $localize`:@@console.tenants.title:Tenants and support`;
  protected readonly description = $localize`:@@console.tenants.description:The directory holds only organization ids and status. Anything inside an organization needs a support grant approved by that organization’s administrator.`;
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

  constructor() {
    void this.directory.first();
    void this.grants.load();
  }

  ngOnChanges(): void {
    const id = this.orgId();
    this.organization.open(id !== undefined && isId(id) ? id.toLowerCase() : null);
  }

  protected reload(): void {
    void this.directory.retry();
    void this.grants.load();
  }

  protected checkAgain(): void {
    void this.grants.watch();
  }

  protected askUsage(orgId: string): void {
    this.request.askUsage(orgId);
    // The new draft replaces the form, so focus waits for the one that replaces it.
    afterNextRender(() => this.form()?.focus(), { injector: this.injector });
  }

  protected backToSettings(): void {
    void this.router.navigateByUrl('/settings');
  }
}
