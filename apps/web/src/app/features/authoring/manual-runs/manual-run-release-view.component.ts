import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { MANUAL_RUN_COPY } from './manual-runs.copy';
import { RUN_RELEASE_COPY } from './manual-run.copy';
import type { RefCheck } from './manual-run.model';

const COPY = {
  idLabel: $localize`:@@authoring.manual-runs.release-picker.id-label:Release ID`,
  copyId: $localize`:@@authoring.manual-runs.release-picker.copy-id:Copy release ID`,
};

/** The bound release as far as the viewer's role can read it; its id is only ever copied. */
@Component({
  selector: 'app-manual-run-release-view',
  imports: [CopyValueButtonComponent],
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
      <app-copy-value-button
        [value]="releaseId() ?? ''"
        [label]="idLabel"
        [copyLabel]="copyIdLabel"
        [iconOnly]="true"
      />
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'inline-flex min-w-0 flex-wrap items-center gap-(--eg-space-2) wrap-anywhere' },
})
export class ManualRunReleaseViewComponent {
  readonly releaseId = input.required<string | null>();
  readonly release = input.required<RefCheck>();

  protected readonly words = MANUAL_RUN_COPY;
  protected readonly copy = RUN_RELEASE_COPY;
  protected readonly idLabel = COPY.idLabel;
  protected readonly copyIdLabel = COPY.copyId;
  protected readonly name = computed(() => escapeFormatChars(this.release().label ?? ''));
}
