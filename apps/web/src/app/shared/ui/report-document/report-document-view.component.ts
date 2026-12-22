import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import type { ReportDocument, ReportSectionId } from './report-document';
import { ReportDocumentBlocksComponent } from './report-document-blocks.component';
import { ReportDocumentCasesComponent } from './report-document-cases.component';
import { REPORT_DOCUMENT_COPY } from './report-document.copy';

/** The stored report as one document, its sections in payload order as in the exported files. */
@Component({
  selector: 'app-report-document-view',
  imports: [HlmButton, ReportDocumentBlocksComponent, ReportDocumentCasesComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  template: `
    <nav
      [attr.aria-label]="copy.sections"
      class="flex min-w-0 flex-wrap gap-(--eg-space-4) text-sm"
    >
      @for (section of document().sections; track section.id) {
        @if (linkSections()) {
          <a
            [attr.href]="'#' + anchor(section.id)"
            class="inline-flex min-h-(--eg-control-touch) items-center text-primary underline-offset-4 wrap-anywhere hover:underline"
            [attr.lang]="document().language"
            (click)="jump($event, section.id)"
            ><bdi>{{ section.title }}</bdi></a
          >
        } @else {
          <button
            hlmBtn
            [variant]="'link'"
            type="button"
            class="h-auto min-h-(--eg-control-touch) px-0 text-start whitespace-normal wrap-anywhere"
            [attr.lang]="document().language"
            (click)="jump($event, section.id)"
          >
            <bdi>{{ section.title }}</bdi>
          </button>
        }
      }
    </nav>
    <div class="grid min-w-0 gap-(--eg-space-7)" data-report-body [attr.lang]="document().language">
      @for (section of document().sections; track section.id) {
        <section class="grid min-w-0 gap-(--eg-space-3)" [attr.data-report-section]="section.id">
          <h2
            tabindex="-1"
            class="m-0 scroll-mt-[calc(var(--eg-topbar-height,calc(2*var(--eg-space-12)))+var(--eg-space-4))] font-(family-name:--eg-font-display) text-lg wrap-anywhere focus-visible:outline-2 focus-visible:outline-ring"
            [id]="anchor(section.id)"
          >
            <bdi>{{ section.title }}</bdi>
          </h2>
          @if (section.id === 'test_cases') {
            <app-report-document-cases
              [blocks]="section.blocks"
              [language]="document().language"
              [caption]="section.title"
            />
          } @else {
            <app-report-document-blocks
              [blocks]="section.blocks"
              [language]="document().language"
            />
          }
        </section>
      }
    </div>
  `,
})
export class ReportDocumentViewComponent {
  private readonly page = inject(DOCUMENT);
  protected readonly copy = REPORT_DOCUMENT_COPY;

  readonly document = input.required<ReportDocument>();
  /** Off where the address fragment carries a secret: a section link would replace it. */
  readonly linkSections = input(true);

  protected anchor(id: ReportSectionId): string {
    return `report-section-${id}`;
  }

  /** A fragment URL resolves against `<base href>` and would reload the app; focus instead. */
  protected jump(event: Event, id: ReportSectionId): void {
    const heading = this.page.getElementById(this.anchor(id));
    if (!heading) return;
    event.preventDefault();
    heading.focus();
    heading.scrollIntoView?.({ block: 'start' });
  }
}
