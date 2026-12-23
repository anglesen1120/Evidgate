import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { ReportDownloadStore } from './report-download.store';
import { REPORT_DOWNLOAD_COPY, REPORT_FORMATS } from './report-view.copy';

/** The three download buttons; guarded buttons stay focusable. */
@Component({
  selector: 'app-report-download-actions',
  imports: [HlmButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `
    @for (format of formats; track format) {
      <button
        hlmBtn
        [variant]="'outline'"
        type="button"
        class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal aria-disabled:cursor-default aria-disabled:text-muted-foreground"
        [id]="'report-download-' + format"
        [attr.aria-disabled]="store.guarded(format) || null"
        [attr.aria-busy]="store.busy() === format || null"
        (click)="store.download(format)"
      >
        {{ store.busy() === format ? copy.preparing(format) : copy.download(format) }}
      </button>
    }
  `,
})
export class ReportDownloadActionsComponent {
  protected readonly store = inject(ReportDownloadStore);
  protected readonly copy = REPORT_DOWNLOAD_COPY;
  protected readonly formats = REPORT_FORMATS;
}
