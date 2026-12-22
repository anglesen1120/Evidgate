import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { AuthoringSectionNavComponent } from '../reports/reports-nav.component';
import { RequirementCoverageComponent } from './requirement-coverage.component';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorComponent } from './requirement-editor.component';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementHistoryComponent } from './requirement-history.component';
import { RequirementHistoryStore } from './requirement-history.store';
import { RequirementLinksComponent } from './requirement-links.component';
import { RequirementsListComponent } from './requirements-list.component';
import { RequirementsRoute } from './requirements-route';
import { RequirementsTreeComponent } from './requirements-tree.component';
import { REQUIREMENTS_COPY } from './requirements.copy';
import { requirementPanel } from './requirements.model';
import { RequirementsStore } from './requirements.store';

@Component({
  selector: 'app-requirements-page',
  templateUrl: './requirements.page.html',
  providers: [
    RequirementsRoute,
    RequirementsStore,
    RequirementEditorStore,
    RequirementHistoryStore,
    RequirementCoverageStore,
  ],
  imports: [
    RouterLink,
    HlmButton,
    HlmTabsImports,
    ShellIconComponent,
    AuthoringSectionNavComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    PageHeaderComponent,
    SectionHeaderComponent,
    InlineFeedbackComponent,
    RequirementsListComponent,
    RequirementsTreeComponent,
    RequirementEditorComponent,
    RequirementHistoryComponent,
    RequirementLinksComponent,
    RequirementCoverageComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class RequirementsPage {
  private readonly router = inject(Router);
  private readonly activated = inject(ActivatedRoute);
  protected readonly route = inject(RequirementsRoute);
  protected readonly editor = inject(RequirementEditorStore);
  protected readonly copy = REQUIREMENTS_COPY;
  protected readonly ownsPageHeading = this.activated.snapshot.data['pageHeadingLevel'] === 1;

  /** The active panel is mirrored to `?panel=` so Back, Forward and deep links keep it. */
  protected selectPanel(value: string): void {
    const panel = requirementPanel(value);
    void this.router.navigate([], {
      relativeTo: this.activated,
      queryParams: { panel: panel === 'editor' ? null : panel },
      queryParamsHandling: 'merge',
    });
  }
}
