// Plans and quotas: the platform plan catalog, publishing a revision, and one organization's plan.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { LoadFailureComponent } from '../settings/load-failure.component';
import { BannerComponent } from '../ui/banner.component';
import { AssignmentCardComponent } from './assignment-card.component';
import { AssignmentStore } from './assignment.store';
import { CatalogStore } from './catalog.store';
import { PlanHistoryStore } from './history.store';
import { PlanCatalogComponent } from './plan-catalog.component';
import { PlanNoticesComponent } from './plan-notices.component';
import { PublishPlanComponent } from './publish-plan.component';

@Component({
  selector: 'ops-plans-page',
  imports: [
    AbsoluteTimeComponent,
    AssignmentCardComponent,
    BannerComponent,
    LoadFailureComponent,
    LoadingPatternComponent,
    PageHeaderComponent,
    PlanCatalogComponent,
    PlanNoticesComponent,
    PublishPlanComponent,
  ],
  providers: [PlanHistoryStore, CatalogStore, AssignmentStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './plans.page.html',
})
export class PlansPage {
  private readonly router = inject(Router);
  protected readonly catalog = inject(CatalogStore);
  protected readonly assignment = inject(AssignmentStore);

  protected readonly title = $localize`:@@console.plans.title:Plans and quotas`;
  protected readonly description = $localize`:@@console.plans.description:Plans are platform-wide. Assigning one to an organization needs an approved support grant with billing:write.`;
  protected readonly assignedHeading = $localize`:@@console.plans.assigned-title:Plan assigned`;
  protected readonly changedHeading = $localize`:@@console.plans.changed-title:The assignment changed before your command`;

  protected readonly assigned = computed(() => {
    const notice = this.assignment.notice();
    if (notice?.kind !== 'assigned') return null;
    const orgId = escapeFormatChars(notice.orgId);
    const plan = $localize`:@@console.plans.revision-name:${escapeFormatChars(notice.code)}:code: · revision ${notice.revision}:revision:`;
    return {
      body: $localize`:@@console.plans.assigned-body:Organization ${orgId}:org: now uses ${plan}:plan:. Assigning a plan posts no credit.`,
      effectiveAt: notice.effectiveAt,
    };
  });

  constructor() {
    void this.catalog.load();
  }

  protected backToSettings(): void {
    void this.router.navigateByUrl('/settings');
  }
}
