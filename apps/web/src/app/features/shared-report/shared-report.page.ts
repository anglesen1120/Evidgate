import { ChangeDetectionStrategy, Component, computed, DestroyRef, inject } from '@angular/core';
import { Meta } from '@angular/platform-browser';
import { HlmButton } from '@evidgate/ui/button';
import { HlmTooltip } from '@evidgate/ui/tooltip';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';
import { ThemeService } from '../../shell/layout/theme.service';
import { AbsoluteTimeComponent } from '../../shared/time/absolute-time.component';
import { PageHeaderComponent } from '../../shared/ui/page-header/page-header.component';
import { ReportAnnouncer } from '../../shared/ui/report-document/report-announcer';
import { ReportDocumentViewComponent } from '../../shared/ui/report-document/report-document-view.component';
import { REPORT_SCOPE_KINDS } from '../../shared/ui/report-document/report-document.copy';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../shared/ui/states/live-status.component';
import { RequestStateComponent } from '../../shared/ui/states/request-state.component';
import { SHARED_REPORT_COPY } from './shared-report.copy';
import { SharedReportStore } from './shared-report.store';

/** Not to be indexed, and no address of this page leaves in a `Referer`. */
const PRIVACY_META = [
  { name: 'robots', content: 'noindex' },
  { name: 'referrer', content: 'no-referrer' },
];

/** The read-only report a share link opens: no session, and no way into the product. */
@Component({
  selector: 'app-shared-report-page',
  templateUrl: './shared-report.page.html',
  providers: [ReportAnnouncer, SharedReportStore],
  imports: [
    HlmButton,
    HlmTooltip,
    ShellIconComponent,
    AbsoluteTimeComponent,
    PageHeaderComponent,
    ReportDocumentViewComponent,
    InlineFeedbackComponent,
    LiveStatusComponent,
    RequestStateComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'box-border flex min-h-dvh min-w-0 flex-col bg-background font-sans text-foreground',
  },
})
export class SharedReportPage {
  protected readonly store = inject(SharedReportStore);
  private readonly announcer = inject(ReportAnnouncer);
  private readonly theme = inject(ThemeService);
  protected readonly isDark = this.theme.isDark;
  protected readonly copy = SHARED_REPORT_COPY;
  protected readonly scopeKinds = REPORT_SCOPE_KINDS;
  protected readonly darkLabel = $localize`:@@shell.theme.dark-mode:Dark mode`;
  protected readonly announcement = computed(() =>
    this.store.unavailable() ? this.copy.unavailableTitle : this.announcer.message(),
  );

  constructor() {
    const meta = inject(Meta);
    const tags = PRIVACY_META.map((tag) => meta.addTag(tag, true));
    inject(DestroyRef).onDestroy(() => {
      for (const tag of tags) if (tag) meta.removeTagElement(tag);
    });
  }

  protected toggleTheme(): void {
    this.theme.toggle();
  }
}
