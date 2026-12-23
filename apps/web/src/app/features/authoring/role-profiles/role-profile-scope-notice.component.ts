import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, inject } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import { InlineFeedbackComponent } from '../../../shared/ui/states';
import { RoleProfileEditorStore } from './role-profile-editor.store';

/**
 * Where focus may land once the retry button is gone, best first: Save, the narrow screen's
 * heading, the selected tab when its panel hides both, and the name when writing is not allowed.
 */
const FOCUS_TARGETS = [
  '[data-role-save]',
  'h2[tabindex="-1"]',
  '[role="tab"][aria-selected="true"]',
  '#role-name',
];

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
          (click)="retry($event)"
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
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly title = $localize`:@@authoring.role-profiles.scope-lost-title:The project of this profile could not be opened again`;

  protected async retry(event: Event): Promise<void> {
    if (this.store.restoring()) return;
    const button = event.currentTarget;
    const hadFocus = this.document.activeElement === button;
    await this.store.restoreScope();
    if (!hadFocus || this.store.unrestored()) return;
    // The block may already be gone, which leaves the body focused; anything else was chosen.
    const focused = this.document.activeElement;
    if (focused === button || focused === this.document.body) this.focusEditor();
  }

  private focusEditor(): void {
    const editor = this.host.nativeElement.closest('[data-role-editor]');
    for (const selector of FOCUS_TARGETS) {
      const target = editor?.querySelector<HTMLElement>(selector);
      target?.focus();
      if (target && this.document.activeElement === target) return;
    }
  }
}
