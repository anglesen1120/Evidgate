// The end of the edit form: what the last write answered and the one control that writes again.
import { ChangeDetectionStrategy, Component, inject, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import { InlineFeedbackComponent } from '../../../shared/ui/states';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { EditorStore } from './editor.store';

@Component({
  selector: 'app-editor-save-bar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmButton, InlineFeedbackComponent, RequestStateComponent],
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
  template: `
    @if (store.failure(); as failure) {
      @if (failure.kind !== 'precondition_failed') {
        <p i18n="@@authoring.editor.save-failed">
          The save was not confirmed. Every draft field is retained.
        </p>
        <app-request-state
          [status]="'error'"
          [error]="failure"
          [retryEligible]="!blocked()"
          (retry)="retry.emit()"
        />
      } @else {
        <!-- Stays mounted behind the comparison so closing it can return focus to its button. -->
        <app-inline-feedback
          data-editor-outdated
          [tone]="'warning'"
          [title]="outdatedTitle"
          [description]="outdatedText"
          [actionLabel]="compareLabel"
          (action)="store.reviewConflict()"
        />
      }
    }
    <button
      hlmBtn
      type="submit"
      class="min-h-(--eg-control-touch) justify-self-start whitespace-normal"
      data-editor-save
      [disabled]="blocked() && !store.saving() && !store.conflictOpen()"
      [attr.aria-disabled]="blocked()"
      [attr.data-disabled]="blocked() ? '' : null"
      [attr.aria-describedby]="
        !store.canWrite() ? 'case-write-reason' : retired() ? 'case-retired-reason' : null
      "
      i18n="@@authoring.editor.save"
    >
      Save new version
    </button>
  `,
})
export class EditorSaveBarComponent {
  protected readonly store = inject(EditorStore);
  readonly blocked = input.required<boolean>();
  readonly retired = input.required<boolean>();
  readonly retry = output<void>();
  protected readonly outdatedTitle = $localize`:@@authoring.editor.outdated-title:Not saved: a newer version exists`;
  protected readonly outdatedText = $localize`:@@authoring.editor.outdated-text:Someone saved this case after you opened it. Your changes are still here.`;
  protected readonly compareLabel = $localize`:@@authoring.editor.compare-saved:Compare with the saved version`;
}
