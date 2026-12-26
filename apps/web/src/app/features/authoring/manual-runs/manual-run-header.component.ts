import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  input,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ManualRunCountsComponent } from './manual-run-counts.component';
import { ManualRunReleaseViewComponent } from './manual-run-release-view.component';
import {
  MANUAL_RUN_COPY,
  MANUAL_RUN_STATE_LABELS,
  MANUAL_RUN_STATE_TONES,
} from './manual-runs.copy';
import { RUN_PAGE_COPY } from './manual-run.copy';
import { releasesOffered } from './manual-run-release-offer';
import type { OutcomeCounts, RefCheck, RunHeader } from './manual-run.model';

/** The run's name, frozen references and live counts, with the two run-level writes. */
@Component({
  selector: 'app-manual-run-header',
  imports: [
    HlmButton,
    StatusPillComponent,
    PageHeaderComponent,
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
    ManualRunCountsComponent,
    ManualRunReleaseViewComponent,
  ],
  template: `
    <app-page-header class="min-w-0" [title]="title()">
      <div appPageHeaderActions class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
        <app-status-pill [tone]="tones[run().state]" [label]="states[run().state]" />
        @if (canWrite()) {
          @if (releases()) {
            <button
              #releaseButton
              hlmBtn
              type="button"
              data-change-release
              [variant]="'outline'"
              class="min-h-(--eg-control-touch) whitespace-normal"
              (click)="bind.emit()"
            >
              {{ copy.changeRelease }}
            </button>
          }
          <button
            #closeButton
            hlmBtn
            type="button"
            data-close-run
            class="min-h-(--eg-control-touch) whitespace-normal aria-disabled:opacity-50"
            [attr.aria-disabled]="closeBlocked() !== null"
            [attr.aria-describedby]="closeBlocked() !== null ? 'manual-run-close-blocked' : null"
            (click)="closeBlocked() === null && closeRun.emit()"
          >
            {{ copy.closeRun }}
          </button>
        }
      </div>
    </app-page-header>
    @if (canWrite() && closeBlocked(); as reason) {
      <p id="manual-run-close-blocked" class="m-0 text-sm text-muted-foreground" data-close-blocked>
        {{ reason }}
      </p>
    }
    <dl
      data-run-facts
      class="m-0 grid min-w-0 gap-(--eg-space-3) max-md:hidden md:grid-cols-[repeat(auto-fit,minmax(12rem,1fr))]"
    >
      <div class="min-w-0">
        <dt class="text-sm text-muted-foreground">{{ words.build }}</dt>
        <dd class="m-0 wrap-anywhere" data-run-build>
          <bdi>{{ build() }}</bdi>
        </dd>
      </div>
      <div class="min-w-0">
        <dt class="text-sm text-muted-foreground">{{ words.release }}</dt>
        <dd class="m-0 min-w-0">
          <app-manual-run-release-view [releaseId]="run().releaseId" [release]="release()" />
        </dd>
      </div>
      <div class="min-w-0">
        <dt class="text-sm text-muted-foreground">{{ copy.environment }}</dt>
        <dd class="m-0 min-w-0">
          @if (run().environmentRevisionId; as environment) {
            <app-copyable-identifier
              [value]="environment"
              [label]="copy.environmentId"
              [compact]="true"
            />
          } @else {
            {{ copy.notSet }}
          }
        </dd>
      </div>
      <div class="min-w-0">
        <dt class="text-sm text-muted-foreground">{{ words.opened }}</dt>
        <dd class="m-0"><app-absolute-time [value]="run().createdAt" /></dd>
      </div>
      @if (run().closedAt; as closedAt) {
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ words.closedAt }}</dt>
          <dd class="m-0"><app-absolute-time [value]="closedAt" /></dd>
        </div>
      }
    </dl>
    <app-manual-run-counts [counts]="counts()" [class.max-md:hidden]="compact()" />
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
})
export class ManualRunHeaderComponent {
  readonly run = input.required<RunHeader>();
  readonly counts = input.required<OutcomeCounts>();
  readonly release = input.required<RefCheck>();
  /** False for a reader and for a closed run: no write control is in the DOM. */
  readonly canWrite = input.required<boolean>();
  readonly closeBlocked = input<string | null>(null);
  /** A case is being read at phone width: facts and counts make room for it. */
  readonly compact = input(false);
  readonly closeRun = output<void>();
  readonly bind = output<void>();

  protected readonly releases = releasesOffered();
  protected readonly copy = RUN_PAGE_COPY;
  protected readonly words = MANUAL_RUN_COPY;
  protected readonly states = MANUAL_RUN_STATE_LABELS;
  protected readonly tones = MANUAL_RUN_STATE_TONES;
  protected readonly title = computed(() => escapeFormatChars(this.run().name));
  protected readonly build = computed(() => escapeFormatChars(this.run().buildLabel));

  private readonly closeButton = viewChild<ElementRef<HTMLButtonElement>>('closeButton');
  private readonly releaseButton = viewChild<ElementRef<HTMLButtonElement>>('releaseButton');

  focusCloseButton(): void {
    this.closeButton()?.nativeElement.focus();
  }

  focusReleaseButton(): void {
    this.releaseButton()?.nativeElement.focus();
  }
}
