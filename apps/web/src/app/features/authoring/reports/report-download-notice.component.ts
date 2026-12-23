import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { ReportFormat } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { REPORT_FILE_TOO_LARGE_FOR_BROWSER } from '../../../core/data/reports-data.service';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { ReportDownloadStore, type ReportDownloadFailure } from './report-download.store';
import {
  REPORT_DOWNLOAD_COPY,
  REPORT_PDF_LIMIT_UNKNOWN,
  REPORT_PDF_LIMITS,
  REPORT_VIEW_COPY,
} from './report-view.copy';
import { ReportViewStore } from './report-view.store';

type Notice =
  | { readonly kind: 'refused'; readonly title: string }
  | { readonly kind: 'gone'; readonly title: string }
  | { readonly kind: 'pdf-limit'; readonly title: string }
  | { readonly kind: 'wait'; readonly pdf: boolean }
  | { readonly kind: 'failed' };

function noticeFor({ format, error }: ReportDownloadFailure): Notice {
  const copy = REPORT_DOWNLOAD_COPY;
  if (error.code === 'report_pdf_limit_exceeded') {
    const reason = error.details.find((detail) => Object.hasOwn(REPORT_PDF_LIMITS, detail.reason));
    const limit = reason ? REPORT_PDF_LIMITS[reason.reason] : undefined;
    return { kind: 'pdf-limit', title: copy.pdfLimit(limit ?? REPORT_PDF_LIMIT_UNKNOWN) };
  }
  if (error.code === 'report_unrenderable') return { kind: 'refused', title: copy.unrenderable };
  if (error.code === REPORT_FILE_TOO_LARGE_FOR_BROWSER)
    return { kind: 'refused', title: error.message };
  if (error.kind === 'payload_too_large') return { kind: 'refused', title: copy.tooLarge };
  if (error.kind === 'forbidden') return { kind: 'gone', title: copy.forbidden };
  if (error.kind === 'not_found') return { kind: 'gone', title: copy.gone };
  if (error.kind === 'rate_limited' || error.kind === 'unavailable')
    return { kind: 'wait', pdf: format === 'pdf' && error.kind === 'rate_limited' };
  return { kind: 'failed' };
}

/** What a refused download means and what can be done next. */
@Component({
  selector: 'app-report-download-notice',
  imports: [HlmButton, RouterLink, InlineFeedbackComponent, RetryAfterComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3) empty:hidden' },
  template: `
    @if (store.failure(); as failure) {
      @if (notice(); as current) {
        @switch (current.kind) {
          @case ('refused') {
            <app-inline-feedback [tone]="'destructive'" [title]="current.title" />
          }
          @case ('gone') {
            <app-inline-feedback [tone]="'destructive'" [title]="current.title">
              @if (view.historyLink(); as link) {
                <a
                  feedbackAction
                  hlmBtn
                  [variant]="'outline'"
                  [size]="'sm'"
                  class="h-auto min-h-(--eg-control-touch) whitespace-normal"
                  [routerLink]="link"
                  >{{ viewCopy.back }}</a
                >
              }
            </app-inline-feedback>
          }
          @case ('pdf-limit') {
            <app-inline-feedback
              [tone]="'warning'"
              [announcement]="'assertive'"
              [title]="current.title"
            >
              @for (format of otherFormats; track format) {
                <button
                  feedbackAction
                  hlmBtn
                  [variant]="'outline'"
                  [size]="'sm'"
                  class="h-auto min-h-(--eg-control-touch) whitespace-normal"
                  type="button"
                  (click)="download(format)"
                >
                  {{ copy.download(format) }}
                </button>
              }
            </app-inline-feedback>
          }
          @case ('wait') {
            @if (current.pdf) {
              <app-inline-feedback
                [tone]="'warning'"
                [announcement]="'off'"
                [title]="copy.pdfBusy"
              />
            }
            <app-retry-after
              [kind]="failure.error.kind === 'unavailable' ? 'unavailable' : 'rate_limited'"
              [retryAfterSeconds]="failure.error.retryAfterSeconds"
              [retryEligible]="current.pdf ? store.pdfWait.ready() : store.retryWait.ready()"
              [busy]="store.busy() !== null"
              [code]="failure.error.code"
              [requestId]="failure.error.requestId"
              (retry)="download(failure.format)"
            />
          }
          @case ('failed') {
            <app-inline-feedback
              [tone]="'destructive'"
              [title]="copy.failed"
              [actionLabel]="copy.retry"
              (action)="download(failure.format)"
            />
          }
        }
      }
    }
  `,
})
export class ReportDownloadNoticeComponent {
  private readonly document = inject(DOCUMENT);
  protected readonly store = inject(ReportDownloadStore);
  protected readonly view = inject(ReportViewStore);
  protected readonly copy = REPORT_DOWNLOAD_COPY;
  protected readonly viewCopy = REPORT_VIEW_COPY;
  protected readonly otherFormats: readonly ReportFormat[] = ['xlsx', 'docx'];
  protected readonly notice = computed(() => {
    const failure = this.store.failure();
    return failure ? noticeFor(failure) : null;
  });

  /** The control pressed here disappears, so focus moves to the matching header button first. */
  protected download(format: ReportFormat): void {
    this.document.getElementById(`report-download-${format}`)?.focus();
    void this.store.download(format);
  }
}
