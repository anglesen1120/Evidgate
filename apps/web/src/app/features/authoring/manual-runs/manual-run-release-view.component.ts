import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { MANUAL_RUN_COPY } from './manual-runs.copy';
import { RUN_RELEASE_COPY } from './manual-run.copy';
import type { RefCheck } from './manual-run.model';

/** The bound release as far as the viewer's role can read it. */
@Component({
  selector: 'app-manual-run-release-view',
  template: `
    @if (!releaseId()) {
      <span [attr.data-release]="'unbound'">{{ words.releaseUnbound }}</span>
    } @else {
      @switch (release().kind) {
        @case ('active') {
          <span [attr.data-release]="'active'"
            ><bdi class="wrap-anywhere">{{ name() }}</bdi> · {{ copy.active }}</span
          >
        }
        @case ('draft') {
          <span [attr.data-release]="'draft'"
            ><bdi class="wrap-anywhere">{{ name() }}</bdi> · {{ copy.draft }}</span
          >
        }
        @case ('unreadable') {
          <span [attr.data-release]="'unreadable'">{{ copy.unreadable }}</span>
        }
        @case ('not-found') {
          <span [attr.data-release]="'not-found'">{{ copy.notFound }}</span>
        }
        @case ('failed') {
          <span [attr.data-release]="'failed'">{{ copy.failed }}</span>
        }
        @default {
          <span [attr.data-release]="'checking'">{{ copy.checking }}</span>
        }
      }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'min-w-0 wrap-anywhere' },
})
export class ManualRunReleaseViewComponent {
  readonly releaseId = input.required<string | null>();
  readonly release = input.required<RefCheck>();

  protected readonly words = MANUAL_RUN_COPY;
  protected readonly copy = RUN_RELEASE_COPY;
  protected readonly name = computed(() => escapeFormatChars(this.release().label ?? ''));
}
