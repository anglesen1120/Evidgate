import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { ManualRunSummaryDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import {
  StatusPillComponent,
  type StatusTone,
} from '../../../shared/ui/chips/status-pill.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';

/** The words the manual run screens use, under the same message ids. */
const STATES: Readonly<Record<ManualRunSummaryDto['state'], string>> = {
  open: $localize`:@@authoring.manual-runs.state.open:Open`,
  closed: $localize`:@@authoring.manual-runs.state.closed:Closed`,
};
const TONES: Readonly<Record<ManualRunSummaryDto['state'], StatusTone>> = {
  open: 'info',
  closed: 'neutral',
};
const COUNTS = [
  ['passed', $localize`:@@authoring.manual-runs.status.passed:Passed`],
  ['failed', $localize`:@@authoring.manual-runs.status.failed:Failed`],
  ['blocked', $localize`:@@authoring.manual-runs.status.blocked:Blocked`],
  ['skipped', $localize`:@@authoring.manual-runs.status.skipped:Skipped`],
  ['not_executed', $localize`:@@authoring.manual-runs.status.not-executed:Not executed`],
  ['total', $localize`:@@authoring.manual-runs.counts.total:Total`],
] as const;

/** The newest manual runs of the project: name, build, state and recorded counts. */
@Component({
  selector: 'app-dashboard-manual-runs',
  imports: [RouterLink, HlmButton, AbsoluteTimeComponent, StatusPillComponent],
  template: `
    <ul class="m-0 grid min-w-0 list-none gap-(--eg-space-4) p-0">
      @for (run of rows(); track run.run_id) {
        <li class="grid min-w-0 gap-(--eg-space-1)" data-manual-run-row>
          <div class="flex min-w-0 flex-wrap items-center justify-between gap-(--eg-space-2)">
            <a
              hlmBtn
              [variant]="'link'"
              class="h-auto min-h-(--eg-control-touch) max-w-full min-w-0 justify-start p-0 text-start whitespace-normal wrap-anywhere"
              [routerLink]="runLink(run.run_id)"
              ><bdi>{{ escape(run.name) }}</bdi></a
            >
            <app-status-pill [tone]="tones[run.state]" [label]="states[run.state]" />
          </div>
          <p class="m-0 text-sm text-muted-foreground wrap-anywhere">
            <bdi>{{ escape(run.build_label) }}</bdi> ·
            <app-absolute-time [value]="run.created_at" />
          </p>
          <dl class="m-0 flex min-w-0 flex-wrap gap-x-(--eg-space-4) text-sm">
            @for (count of counts; track count[0]) {
              <div class="flex gap-(--eg-space-1)" [attr.data-count]="count[0]">
                <dt class="text-muted-foreground">{{ count[1] }}</dt>
                <dd class="m-0 tabular-nums">{{ run.counts[count[0]] }}</dd>
              </div>
            }
          </dl>
        </li>
      }
    </ul>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class DashboardManualRunsComponent {
  readonly rows = input.required<readonly ManualRunSummaryDto[]>();
  /** The manual run list of this project; a run's page is one segment below it. */
  readonly link = input.required<readonly string[]>();

  protected readonly states = STATES;
  protected readonly tones = TONES;
  protected readonly counts = COUNTS;
  protected readonly escape = escapeFormatChars;

  protected runLink(runId: string): readonly string[] {
    return [...this.link(), runId];
  }
}
