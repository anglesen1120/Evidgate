// The screen of one settings group: current value, active revision and history.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmButton } from '@evidgate/ui/button';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { SignInAgainComponent } from '../session/sign-in-again.component';
import { BannerComponent } from '../ui/banner.component';
import { ConflictPanelComponent } from './conflict-panel.component';
import { CurrentValueFormComponent } from './current-value-form.component';
import { RevisionFactsComponent } from './revision-facts.component';
import { RevisionHistoryComponent } from './revision-history.component';
import { SettingsStore } from './settings.store';

@Component({
  selector: 'ops-settings-page',
  imports: [
    BannerComponent,
    SignInAgainComponent,
    ConflictPanelComponent,
    CurrentValueFormComponent,
    HlmBadge,
    HlmButton,
    LoadingPatternComponent,
    PageHeaderComponent,
    RevisionFactsComponent,
    RevisionHistoryComponent,
  ],
  providers: [SettingsStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './settings.page.html',
})
export class SettingsPage {
  protected readonly store = inject(SettingsStore);

  protected readonly failed = computed(() => {
    const screen = this.store.screen();
    return screen.status === 'failed' ? screen.error : null;
  });
  protected readonly requestId = computed(() => {
    const id = this.failed()?.requestId ?? null;
    return id === null ? null : escapeFormatChars(id);
  });
  protected readonly refusedHeading = $localize`:@@console.state.refused-title:The server refused this request`;
  protected readonly failedHeading = $localize`:@@console.state.failed-title:This screen could not be loaded`;
  protected readonly usedCurrentHeading = $localize`:@@console.notice.used-current-title:The form shows the current values`;
  protected readonly keptHeading = $localize`:@@console.notice.kept-title:Your values are still in the form`;

  constructor() {
    void this.store.load();
  }

  protected publishedHeading(revision: number): string {
    return $localize`:@@console.notice.published-title:Revision ${revision}:revision: published`;
  }

  protected copiedText(revision: number): string {
    return $localize`:@@console.notice.copied:The value of revision ${revision}:revision: is now in the form. Nothing is published.`;
  }
}
