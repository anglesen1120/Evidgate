// The screen of one settings group: current value, active revision and history.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';

import { CurrentValueFormComponent } from './current-value-form.component';
import { LoadFailureComponent } from './load-failure.component';
import { RevisionFactsComponent } from './revision-facts.component';
import { RevisionHistoryComponent } from './revision-history.component';
import { SettingsNoticesComponent } from './settings-notices.component';
import { SettingsStore } from './settings.store';

@Component({
  selector: 'ops-settings-page',
  imports: [
    CurrentValueFormComponent,
    LoadFailureComponent,
    LoadingPatternComponent,
    PageHeaderComponent,
    RevisionFactsComponent,
    RevisionHistoryComponent,
    SettingsNoticesComponent,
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

  constructor() {
    void this.store.load();
  }
}
