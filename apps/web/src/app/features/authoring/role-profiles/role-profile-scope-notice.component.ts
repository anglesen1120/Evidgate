import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import { InlineFeedbackComponent } from '../../../shared/ui/states';
import { RoleProfileEditorStore } from './role-profile-editor.store';

/** Why saving is held after the session could not be moved back to the opened project. */
@Component({
  selector: 'app-role-profile-scope-notice',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmButton, InlineFeedbackComponent],
  host: { class: 'block min-w-0' },
  template: `
    @if (store.unrestored()) {
      <app-inline-feedback data-role-scope-lost [tone]="'destructive'" [title]="title">
        <span id="role-scope-lost" i18n="@@authoring.role-profiles.scope-lost">
          Nothing can be saved until it opens. Your draft is kept.
        </span>
        <button
          feedbackAction
          hlmBtn
          type="button"
          [variant]="'outline'"
          [size]="'sm'"
          class="pointer-coarse:min-h-(--eg-control-touch)"
          data-role-scope-retry
          [attr.aria-disabled]="store.restoring() || null"
          [attr.aria-busy]="store.restoring()"
          (click)="retry()"
          i18n="@@authoring.role-profiles.scope-retry"
        >
          Try again
        </button>
      </app-inline-feedback>
    }
  `,
})
export class RoleProfileScopeNoticeComponent {
  protected readonly store = inject(RoleProfileEditorStore);
  protected readonly title = $localize`:@@authoring.role-profiles.scope-lost-title:The project of this profile could not be opened again`;

  protected retry(): void {
    if (!this.store.restoring()) void this.store.restoreScope();
  }
}
