import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { ReportBlock } from './report-blocks';
import type { ReportLanguage } from './report-document';
import { layoutItems } from './report-document-layout';
import { ReportDocumentTableComponent } from './report-document-table.component';

/** Headings, prose, key/value pairs and tables of one section or one test case. */
@Component({
  selector: 'app-report-document-blocks',
  imports: [ReportDocumentTableComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
  template: `
    @for (item of items(); track $index) {
      @switch (item.kind) {
        @case ('heading') {
          <h3 class="m-0 font-(family-name:--eg-font-display) text-base wrap-anywhere">
            <bdi>{{ item.text }}</bdi>
          </h3>
        }
        @case ('paragraph') {
          <p class="m-0 whitespace-pre-wrap wrap-anywhere">
            <bdi>{{ item.text }}</bdi>
          </p>
        }
        @case ('facts') {
          <dl
            class="m-0 grid min-w-0 gap-x-(--eg-space-4) gap-y-(--eg-space-2) text-sm md:grid-cols-[minmax(10rem,16rem)_minmax(0,1fr)]"
          >
            @for (row of item.rows; track $index) {
              <dt class="text-muted-foreground wrap-anywhere">
                <bdi>{{ row[0] }}</bdi>
              </dt>
              <dd class="m-0 whitespace-pre-wrap wrap-anywhere">
                <bdi>{{ row[1] }}</bdi>
              </dd>
            }
          </dl>
        }
        @case ('table') {
          <app-report-document-table
            [caption]="item.caption"
            [columns]="item.columns"
            [rows]="item.rows"
            [status]="item.status"
            [copyIds]="item.copyIds"
          />
        }
        @case ('none') {
          <p class="m-0 text-sm text-muted-foreground wrap-anywhere" data-report-none>
            <bdi>{{ item.text }}</bdi>
          </p>
        }
      }
    }
  `,
})
export class ReportDocumentBlocksComponent {
  readonly blocks = input.required<readonly ReportBlock[]>();
  readonly language = input.required<ReportLanguage>();
  /** Names the tables of a test case, which have no heading of their own. */
  readonly captionPrefix = input<string | null>(null);

  protected readonly items = computed(() =>
    layoutItems(this.blocks(), this.language(), this.captionPrefix()),
  );
}
