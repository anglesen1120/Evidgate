import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { ManualRunPeople } from './manual-run-people.store';
import { MANUAL_RUN_COPY } from './manual-runs.copy';

const COPY = {
  member: $localize`:@@authoring.manual-runs.recorder.member:Project member`,
  loading: $localize`:@@authoring.manual-runs.recorder.loading:Loading name…`,
  failed: $localize`:@@authoring.manual-runs.recorder.failed:Member names could not be loaded.`,
  idLabel: $localize`:@@authoring.manual-runs.recorder.id-label:Recorder ID`,
  copyId: $localize`:@@authoring.manual-runs.recorder.copy-id:Copy recorder ID`,
};

/** The person who recorded a result, by name; the membership id is only ever copied. */
@Component({
  selector: 'app-manual-run-recorder',
  imports: [HlmButton, CopyValueButtonComponent],
  template: `
    <span class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
      <bdi class="min-w-0 wrap-anywhere" data-recorder>{{ text() }}</bdi>
      <app-copy-value-button
        [value]="membershipId()"
        [label]="copy.idLabel"
        [copyLabel]="copy.copyId"
        [iconOnly]="true"
      />
    </span>
    @if (people.failed()) {
      <span class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2) text-sm" role="status">
        <span class="text-muted-foreground">{{ copy.failed }}</span>
        <button
          hlmBtn
          type="button"
          data-recorder-retry
          [variant]="'outline'"
          class="min-h-(--eg-control-touch)"
          [disabled]="!people.retryReady()"
          (click)="people.retry()"
        >
          {{ retryText }}
        </button>
      </span>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-1)' },
})
export class ManualRunRecorderComponent {
  protected readonly people = inject(ManualRunPeople);
  readonly membershipId = input.required<string>();

  protected readonly copy = COPY;
  protected readonly retryText = MANUAL_RUN_COPY.retry;
  protected readonly text = computed(
    () =>
      this.people.nameOf(this.membershipId()) ??
      (this.people.loading() ? COPY.loading : COPY.member),
  );

  constructor() {
    this.people.want();
  }
}
