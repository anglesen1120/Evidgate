import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  linkedSignal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { SessionStore } from '../../../core/session/session.store';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { MANUAL_RUN_COPY } from '../manual-runs/manual-runs.copy';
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
import { requirementPanel, type RequirementBrowseView } from './requirements.model';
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
    HlmIcon,
    HlmTabsImports,
    ForbiddenPatternComponent,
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
  host: {
    class: 'grid min-w-0 gap-(--eg-space-5)',
    '(keydown.escape)': 'closeBrowse($event)',
  },
})
export class RequirementsPage {
  private readonly router = inject(Router);
  private readonly activated = inject(ActivatedRoute);
  private readonly document = inject(DOCUMENT);
  private readonly session = inject(SessionStore);
  protected readonly route = inject(RequirementsRoute);
  protected readonly editor = inject(RequirementEditorStore);
  protected readonly requirements = inject(RequirementsStore);
  protected readonly copy = REQUIREMENTS_COPY;
  protected readonly startRunLabel = MANUAL_RUN_COPY.startManualRun;
  protected readonly canStartRun = computed(() => this.session.has('manual_run:write'));
  protected readonly canGenerate = computed(() => this.session.has('authoring:generate'));
  protected readonly ownsPageHeading = this.activated.snapshot.data['pageHeadingLevel'] === 1;
  protected readonly views: readonly { value: RequirementBrowseView; label: string }[] = [
    { value: 'list', label: REQUIREMENTS_COPY.viewList },
    { value: 'tree', label: REQUIREMENTS_COPY.viewTree },
  ];
  /** Below the rail width the hierarchy is a disclosure; a new selection closes it. */
  protected readonly browsing = linkedSignal({
    source: computed(() => `${this.route.mode()}:${this.route.requirementId()}`),
    computation: () => false,
  });
  private readonly toggle = viewChild<ElementRef<HTMLElement>>('browseToggle');
  private readonly hierarchy = viewChild<ElementRef<HTMLElement>>('hierarchy');
  private readonly disclosure = viewChild<ElementRef<HTMLElement>>('disclosure');

  constructor() {
    // Selecting from the open disclosure hides the tree: move focus off the hidden row. At rail
    // width the toggle is hidden, so the browser ignores the focus call and the row keeps it.
    afterRenderEffect(() => {
      this.route.requirementId();
      if (this.hierarchy()?.nativeElement.contains(this.document.activeElement)) {
        this.toggle()?.nativeElement.focus();
      }
    });
  }

  protected closeBrowse(event: Event): void {
    // Escape elsewhere on the page belongs to the editor and its dialogs.
    const { target } = event;
    if (!this.browsing() || !(target instanceof Node)) return;
    if (!this.disclosure()?.nativeElement.contains(target)) return;
    event.preventDefault();
    this.browsing.set(false);
    this.toggle()?.nativeElement.focus();
  }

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
