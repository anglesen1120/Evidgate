import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { HashChipComponent } from '../../../shared/ui/chips/hash-chip.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { ReportDocumentViewComponent } from './report-document-view.component';
import { ReportDownloadActionsComponent } from './report-download-actions.component';
import { ReportDownloadNoticeComponent } from './report-download-notice.component';
import { ReportDownloadStore } from './report-download.store';
import { ReportViewAnnouncer } from './report-view-announcer';
import { REPORT_LANGUAGES, REPORT_SCOPE_KINDS, REPORT_VIEW_COPY } from './report-view.copy';
import { ReportViewStore } from './report-view.store';

@Component({
  selector: 'app-report-view-page',
  templateUrl: './report-view.page.html',
  providers: [ReportViewAnnouncer, ReportViewStore, ReportDownloadStore],
  imports: [
    RouterLink,
    HlmButton,
    ShellIconComponent,
    HashChipComponent,
    PageHeaderComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    LiveStatusComponent,
    RequestStateComponent,
    AbsoluteTimeComponent,
    ReportDocumentViewComponent,
    ReportDownloadActionsComponent,
    ReportDownloadNoticeComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class ReportViewPage {
  protected readonly view = inject(ReportViewStore);
  protected readonly announcer = inject(ReportViewAnnouncer);
  protected readonly copy = REPORT_VIEW_COPY;
  protected readonly scopeKinds = REPORT_SCOPE_KINDS;
  protected readonly languages = REPORT_LANGUAGES;
}
