import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  linkedSignal,
  LOCALE_ID,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';
import { DataTablePagerComponent } from '../data-table/data-table-pager.component';
import type { ReportBlock } from './report-blocks';
import type { ReportLanguage } from './report-document';
import { ReportDocumentBlocksComponent } from './report-document-blocks.component';
import { caseGroups, caseSlice, REPORT_NONE } from './report-document-layout';
import { ReportAnnouncer } from './report-announcer';
import { REPORT_DOCUMENT_COPY } from './report-document.copy';

const PAGE_SIZE = 20;

/** Test cases by feature, twenty per page across features, each closed until it is asked for. */
@Component({
  selector: 'app-report-document-cases',
  imports: [HlmButton, HlmIcon, DataTablePagerComponent, ReportDocumentBlocksComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
  template: `
    @if (total() > 0) {
      <button
        hlmBtn
        [variant]="'outline'"
        [size]="'sm'"
        type="button"
        class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
        data-report-expand
        [attr.lang]="locale"
        (click)="toggleAll()"
      >
        {{ allOpen() ? copy.collapseAll : copy.expandAll }}
      </button>
    }
    @for (group of visible(); track group.key) {
      <h3 class="m-0 font-(family-name:--eg-font-display) text-base wrap-anywhere">
        <bdi>{{ group.title }}</bdi>
      </h3>
      @if (group.path; as path) {
        <p class="m-0 text-sm text-muted-foreground wrap-anywhere">
          <bdi>{{ path }}</bdi>
        </p>
      }
      @for (testCase of group.cases; track testCase.key) {
        <div class="grid min-w-0 gap-(--eg-space-3)">
          <h4 class="m-0 min-w-0">
            <button
              hlmBtn
              [variant]="'ghost'"
              type="button"
              class="h-auto min-h-(--eg-control-touch) max-w-full justify-start text-start whitespace-normal wrap-anywhere"
              data-report-case
              [attr.aria-expanded]="opened().has(testCase.key)"
              [attr.aria-controls]="
                opened().has(testCase.key) ? 'report-case-' + testCase.key : null
              "
              (click)="toggle(testCase.key)"
            >
              <hlm-icon
                aria-hidden="true"
                [name]="opened().has(testCase.key) ? 'lucideChevronDown' : 'lucideChevronRight'"
              />
              <bdi>{{ testCase.title }}</bdi>
            </button>
          </h4>
          @if (opened().has(testCase.key)) {
            <app-report-document-blocks
              [id]="'report-case-' + testCase.key"
              [blocks]="testCase.blocks"
              [language]="language()"
              [captionPrefix]="testCase.title"
            />
          }
        </div>
      }
    }
    @if (groups().length === 0) {
      <p class="m-0 text-sm text-muted-foreground" data-report-none>{{ none() }}</p>
    }
    @if (total() > smallest) {
      <app-data-table-pager
        [attr.lang]="locale"
        [page]="page()"
        [pageSize]="pageSize()"
        [total]="total()"
        [count]="shown().length"
        [hasNext]="page() * pageSize() < total()"
        (previous)="show(page() - 1)"
        (next)="show(page() + 1)"
        (pageSizeChange)="resize($event)"
      />
    }
  `,
})
export class ReportDocumentCasesComponent {
  private readonly announcer = inject(ReportAnnouncer);
  protected readonly locale = inject(LOCALE_ID);
  protected readonly copy = REPORT_DOCUMENT_COPY;
  protected readonly smallest = PAGE_SIZE;

  readonly blocks = input.required<readonly ReportBlock[]>();
  readonly language = input.required<ReportLanguage>();
  /** The section title, spoken with the page number. */
  readonly caption = input.required<string>();

  protected readonly groups = computed(() => caseGroups(this.blocks()));
  protected readonly total = computed(() =>
    this.groups().reduce((sum, group) => sum + group.cases.length, 0),
  );
  protected readonly pageSize = linkedSignal<unknown, number>({
    source: this.blocks,
    computation: () => PAGE_SIZE,
  });
  protected readonly page = linkedSignal<unknown, number>({
    source: this.blocks,
    computation: () => 1,
  });
  protected readonly opened = linkedSignal<unknown, ReadonlySet<number>>({
    source: this.blocks,
    computation: () => new Set<number>(),
  });
  protected readonly visible = computed(() => {
    const start = (this.page() - 1) * this.pageSize();
    return caseSlice(this.groups(), start, start + this.pageSize());
  });
  protected readonly shown = computed(() => this.visible().flatMap((group) => group.cases));
  protected readonly allOpen = computed(() =>
    this.shown().every((testCase) => this.opened().has(testCase.key)),
  );
  protected readonly none = computed(() => REPORT_NONE[this.language()]);

  protected toggle(key: number): void {
    const next = new Set(this.opened());
    if (!next.delete(key)) next.add(key);
    this.opened.set(next);
  }

  protected toggleAll(): void {
    const next = new Set(this.opened());
    const close = this.allOpen();
    for (const testCase of this.shown()) {
      if (close) next.delete(testCase.key);
      else next.add(testCase.key);
    }
    this.opened.set(next);
  }

  protected show(page: number): void {
    this.page.set(page);
    this.announcer.message.set(this.copy.page(page, this.caption()));
  }

  protected resize(size: number): void {
    this.pageSize.set(size);
    this.show(1);
  }
}
