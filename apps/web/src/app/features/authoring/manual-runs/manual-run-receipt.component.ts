import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  input,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { HashChipComponent } from '../../../shared/ui/chips/hash-chip.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { MANUAL_RUN_COPY } from './manual-runs.copy';
import { ManualRunReleaseViewComponent } from './manual-run-release-view.component';
import { RUN_CLOSE_COPY, RUN_PAGE_COPY, RUN_RECEIPT_COPY } from './manual-run.copy';
import type { RefCheck, RunHeader } from './manual-run.model';

/** What closing froze. A report is offered only with the report builder's own write right. */
@Component({
  selector: 'app-manual-run-receipt',
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    AbsoluteTimeComponent,
    HashChipComponent,
    CopyableIdentifierComponent,
    ManualRunReleaseViewComponent,
  ],
  template: `
    <section hlmCard class="grid min-w-0 gap-(--eg-space-4) p-(--eg-space-5)">
      <h2 #heading tabindex="-1" class="m-0 text-lg font-semibold" data-receipt-heading>
        {{ copy.title }}
      </h2>
      <dl class="m-0 grid min-w-0 gap-(--eg-space-3) sm:grid-cols-2">
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ words.closedAt }}</dt>
          <dd class="m-0">
            @if (header().closedAt; as closedAt) {
              <app-absolute-time [value]="closedAt" />
            }
          </dd>
        </div>
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ copy.cases }}</dt>
          <dd class="m-0 tabular-nums" data-receipt-cases>{{ header().caseCount }}</dd>
        </div>
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ copy.withoutResult }}</dt>
          <dd class="m-0 tabular-nums" data-receipt-without-result>
            {{ header().counts.not_executed }}
          </dd>
        </div>
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ words.release }}</dt>
          <dd class="m-0 min-w-0">
            <app-manual-run-release-view [releaseId]="header().releaseId" [release]="release()" />
          </dd>
        </div>
        @if (header().manualEvidenceRevisionId; as revision) {
          <div class="min-w-0 sm:col-span-2">
            <dt class="text-sm text-muted-foreground">{{ copy.revision }}</dt>
            <dd class="m-0 min-w-0">
              <app-copyable-identifier
                [value]="revision"
                [label]="copy.revision"
                [compact]="true"
              />
            </dd>
          </div>
        }
        @if (header().contentHash; as hash) {
          <div class="min-w-0 sm:col-span-2">
            <dt class="text-sm text-muted-foreground">{{ copy.hash }}</dt>
            <dd class="m-0 min-w-0"><app-hash-chip [value]="hash" /></dd>
          </div>
        }
      </dl>
      @if (header().releaseId) {
        <p class="m-0 text-sm" data-receipt-separate>{{ separate }}</p>
      }
      @if (reportCommands(); as commands) {
        <div data-report>
          <a
            hlmBtn
            data-report-link
            class="min-h-(--eg-control-touch) max-md:hidden"
            [routerLink]="commands"
            [queryParams]="reportQuery()"
          >
            {{ copy.createReport }}
          </a>
          <p class="m-0 text-sm text-muted-foreground md:hidden" data-report-wider>
            {{ widerScreen }}
          </p>
        </div>
      }
    </section>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class ManualRunReceiptComponent {
  readonly header = input.required<RunHeader>();
  readonly release = input.required<RefCheck>();
  /** `reports/new` under the project's authoring route; null without the report right. */
  readonly reportCommands = input<readonly string[] | null>(null);

  protected readonly copy = RUN_RECEIPT_COPY;
  protected readonly separate = RUN_CLOSE_COPY.separate;
  protected readonly widerScreen = RUN_PAGE_COPY.narrowReport;
  protected readonly words = MANUAL_RUN_COPY;
  protected readonly reportQuery = computed(() => ({ manual_run_id: this.header().runId }));
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  focusHeading(): void {
    this.heading().nativeElement.focus();
  }
}
