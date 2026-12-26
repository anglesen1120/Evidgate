import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';

import type { ApiError } from '../../../core/http/api-error';
import { retryReady } from '../../../shared/time/retry-ready';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import type { TestabilityStatus } from '../data/script-list.store';
import type { ProjectTestabilityDto } from '../data/script-model';
import { TESTABILITY_COPY } from '../view/script-copy';

/** The project's served testability measurement; a missing score is said in words, never shown as 0. */
@Component({
  selector: 'app-script-testability',
  imports: [NgTemplateOutlet, AbsoluteTimeComponent, InlineFeedbackComponent, ShellIconComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'block min-w-0 rounded-lg border border-border bg-card p-(--eg-space-5)',
    'data-testability': '',
  },
  template: `
    @if (nested()) {
      <h3 class="eg-type-subsection-title flex items-center gap-(--eg-space-3)">
        <ng-container [ngTemplateOutlet]="heading" />
      </h3>
    } @else {
      <h2 class="eg-type-section-title flex items-center gap-(--eg-space-3)">
        <ng-container [ngTemplateOutlet]="heading" />
      </h2>
    }
    <ng-template #heading>
      <span
        class="grid size-8 shrink-0 place-items-center rounded-lg bg-(--eg-accent-soft) text-(--eg-accent)"
      >
        <app-shell-icon name="grid" />
      </span>
      {{ nested() ? copy.projectTitle : copy.title }}
    </ng-template>
    @switch (status()) {
      @case ('loading') {
        <p class="m-0 mt-(--eg-space-3) text-muted-foreground" role="status">{{ copy.loading }}</p>
      }
      @case ('error') {
        <app-inline-feedback
          class="mt-(--eg-space-3)"
          data-testability-error
          [tone]="'warning'"
          [title]="copy.unavailable"
          [description]="errorText()"
          [actionLabel]="copy.reload"
          [actionDisabled]="!ready()"
          (action)="reload.emit()"
        />
      }
      @default {
        @if (score() !== null) {
          <p class="m-0 mt-(--eg-space-3) text-xl font-semibold tabular-nums" data-score>
            {{ score() }} / 100
          </p>
        } @else {
          <p class="m-0 mt-(--eg-space-3) text-sm text-muted-foreground" [attr.data-score]="'none'">
            {{ copy.noScore }}
          </p>
          <p class="m-0 mt-(--eg-space-2) max-w-prose text-sm text-muted-foreground">
            {{ copy.noEvidence }}
          </p>
        }
        @if (testability()?.measured_at; as at) {
          <p class="m-0 mt-(--eg-space-2) text-sm text-muted-foreground">
            {{ copy.measured }} <app-absolute-time [value]="at" />
          </p>
        } @else {
          <p class="m-0 mt-(--eg-space-2) text-sm text-muted-foreground" data-never-measured>
            {{ copy.neverMeasured }}
          </p>
        }
        @if (testability()?.evidence_counts; as counts) {
          <p class="m-0 mt-(--eg-space-1) text-sm text-muted-foreground" data-evidence-counts>
            <ng-container i18n="@@scripts.testability.counts"
              >Steps: {{ counts.bound }} bound, {{ counts.unbound }} unbound,
              {{ counts.not_applicable }} not applicable, from {{ counts.cases }} measured
              cases.</ng-container
            >
          </p>
        }
      }
    }
  `,
})
export class ScriptTestabilityComponent {
  readonly testability = input.required<ProjectTestabilityDto | null>();
  readonly status = input.required<TestabilityStatus>();
  readonly error = input.required<ApiError | null>();
  /** Inside the script dialog it sits one heading level down and says whose score it is. */
  readonly nested = input(false);
  readonly reload = output<void>();

  protected readonly copy = TESTABILITY_COPY;
  protected readonly ready = retryReady(this.error);
  protected readonly score = computed(() => this.testability()?.score ?? null);
  protected readonly errorText = computed(() => this.error()?.message);
}
