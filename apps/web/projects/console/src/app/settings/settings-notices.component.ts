// What the last action on a group did: the conflict comparison, the outcome banner and a refused
// publish. A screen with several groups places one per group above its forms.

import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import { SignInAgainComponent } from '../session/sign-in-again.component';
import { BannerComponent } from '../ui/banner.component';
import { ConflictPanelComponent } from './conflict-panel.component';
import type { SettingsStore } from './settings.store';

@Component({
  selector: 'ops-settings-notices',
  imports: [BannerComponent, ConflictPanelComponent, HlmButton, SignInAgainComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  templateUrl: './settings-notices.component.html',
})
export class SettingsNoticesComponent {
  readonly store = input.required<SettingsStore>();

  protected readonly published = computed(() => {
    const store = this.store();
    const notice = store.notice();
    return notice?.kind === 'published'
      ? store.group.published(notice.revision, notice.values)
      : null;
  });
  protected readonly usedCurrentHeading = $localize`:@@console.notice.used-current-title:The form shows the current values`;
  protected readonly keptHeading = $localize`:@@console.notice.kept-title:Your values are still in the form`;
  // A refusal needs a heading even when the server's gives none: it is what focus lands on, so the
  // operator sees the answer from the button far below.
  protected readonly notSavedHeading = $localize`:@@console.publish.not-saved-title:The change was not saved`;
  protected readonly unconfirmedHeading = $localize`:@@console.publish.unconfirmed-title:The change may not have been saved`;

  protected copiedText(revision: number): string {
    return $localize`:@@console.notice.copied:The value of revision ${revision}:revision: is now in the form. Nothing is published.`;
  }
}
