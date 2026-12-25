import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { SessionStore } from '../../../core/session/session.store';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { ImportExportDataService } from './import-export-data.service';
import { ImportPanelComponent } from './import-panel.component';
import { ExportPanelComponent } from './export-panel.component';
import { ImportStore } from './import.store';
import { ExportStore } from './export.store';
import { AUTHORING_READ, IMPEX_COPY } from './import-export.copy';

@Component({
  selector: 'app-authoring-import-export-page',
  providers: [ImportExportDataService, ImportStore, ExportStore],
  imports: [
    RouterLink,
    NgTemplateOutlet,
    HlmButton,
    HlmTabsImports,
    PageHeaderComponent,
    SectionHeaderComponent,
    InlineFeedbackComponent,
    ImportPanelComponent,
    ExportPanelComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="min-w-0">
      @if (ownsPageHeading) {
        <app-page-header [title]="copy.title" [description]="copy.description">
          <ng-container ngProjectAs="[appPageHeaderActions]" [ngTemplateOutlet]="facts" />
        </app-page-header>
      } @else {
        <app-section-header [title]="copy.title" [description]="copy.description">
          <ng-container ngProjectAs="[appSectionHeaderActions]" [ngTemplateOutlet]="facts" />
        </app-section-header>
      }
    </header>
    <ng-template #facts>
      @if (session.currentProject(); as project) {
        <dl
          class="m-0 flex min-w-0 flex-wrap items-baseline gap-x-(--eg-space-2) text-xs text-muted-foreground"
          [attr.aria-label]="copy.context"
        >
          <div>
            <dt class="sr-only">{{ copy.project }}</dt>
            <dd class="m-0 font-medium wrap-anywhere">
              <bdi>{{ project.name }}</bdi>
            </dd>
          </div>
          <div class="flex flex-wrap items-baseline gap-x-(--eg-space-2)">
            <dt>
              <span aria-hidden="true">·</span><span class="sr-only">{{ copy.prefix }}</span>
            </dt>
            <dd class="m-0 font-mono wrap-anywhere" data-import-prefix>
              <bdi>{{ project.case_prefix }}</bdi>
            </dd>
          </div>
        </dl>
      }
    </ng-template>
    <ng-template #links>
      <div class="flex min-w-0 flex-wrap items-center gap-x-(--eg-space-5)" data-impex-links>
        @if (fromRequirements() && session.has(readPermission)) {
          <a
            hlmBtn
            [variant]="'link'"
            [routerLink]="['../requirements']"
            data-view-requirements
            class="min-h-(--eg-control-touch) w-fit px-(--eg-space-0) whitespace-normal"
            >{{ copy.viewRequirements }}</a
          >
        }
        <a
          hlmBtn
          [variant]="'link'"
          [routerLink]="['../']"
          class="min-h-(--eg-control-touch) w-fit px-(--eg-space-0) whitespace-normal"
          >{{ copy.back }}</a
        >
      </div>
    </ng-template>
    @if (session.has(readPermission)) {
      <div
        hlmTabs
        [tab]="tab()"
        (tabActivated)="tab.set($event)"
        class="min-w-0 gap-(--eg-space-5)"
      >
        <div class="flex min-w-0 flex-wrap items-center justify-between gap-(--eg-space-3)">
          <div
            hlmTabsList
            [variant]="'line'"
            [attr.aria-label]="copy.title"
            class="h-auto w-fit min-w-0 max-w-full flex-nowrap justify-start overflow-x-auto overscroll-x-contain p-(--eg-space-2)"
          >
            <button
              type="button"
              [hlmTabsTrigger]="'import'"
              class="min-h-(--eg-control-touch) flex-none whitespace-nowrap"
              data-impex-import-tab
            >
              {{ copy.importTab }}
            </button>
            <button
              type="button"
              [hlmTabsTrigger]="'export'"
              class="min-h-(--eg-control-touch) flex-none whitespace-nowrap"
              data-impex-export-tab
            >
              {{ copy.exportTab }}
            </button>
          </div>
          <ng-container [ngTemplateOutlet]="links" />
        </div>
        <div
          [hlmTabsContent]="'import'"
          [attr.tabindex]="tab() === 'import' ? 0 : -1"
          class="min-w-0 focus-visible:outline-2 focus-visible:outline-ring"
        >
          <app-authoring-import-panel />
        </div>
        <div
          [hlmTabsContent]="'export'"
          [attr.tabindex]="tab() === 'export' ? 0 : -1"
          class="min-w-0 focus-visible:outline-2 focus-visible:outline-ring"
        >
          <app-authoring-export-panel />
        </div>
      </div>
    } @else {
      <ng-container [ngTemplateOutlet]="links" />
      <app-inline-feedback [title]="copy.denied" [tone]="'warning'" />
    }
  `,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class ImportExportPage {
  protected readonly session = inject(SessionStore);
  private readonly route = inject(ActivatedRoute);
  protected readonly ownsPageHeading = this.route.snapshot.data['pageHeadingLevel'] === 1;
  private readonly query = toSignal(this.route.queryParamMap);
  // The query only selects this fixed destination; it never supplies a URL.
  protected readonly fromRequirements = computed(
    () => this.query()?.get('returnTo') === 'requirements',
  );
  protected readonly readPermission = AUTHORING_READ;
  protected readonly copy = IMPEX_COPY;
  protected readonly tab = signal('import');
}
