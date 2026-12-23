// How customers sign in: one card per identity provider, then each provider's revisions. Every card
// has its own store, so a draft, a refusal or a conflict on one leaves the other as it was.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';

import { CurrentValueFormComponent } from '../settings/current-value-form.component';
import { LoadFailureComponent } from '../settings/load-failure.component';
import { RevisionFactsComponent } from '../settings/revision-facts.component';
import { RevisionHistoryComponent } from '../settings/revision-history.component';
import { SettingsNoticesComponent } from '../settings/settings-notices.component';
import {
  createSettingsStore,
  type ScreenState,
  type SettingsStore,
} from '../settings/settings.store';
import { SIGN_IN_GROUPS } from './sign-in.groups';

@Component({
  selector: 'ops-customer-sign-in-page',
  imports: [
    CurrentValueFormComponent,
    LoadFailureComponent,
    LoadingPatternComponent,
    PageHeaderComponent,
    RevisionFactsComponent,
    RevisionHistoryComponent,
    SettingsNoticesComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './customer-sign-in.page.html',
})
export class CustomerSignInPage {
  private readonly router = inject(Router);
  protected readonly stores = SIGN_IN_GROUPS.map((group) => createSettingsStore(group));

  protected readonly title = $localize`:@@console.sign-in-settings.title:Customer sign-in`;
  protected readonly description = SIGN_IN_GROUPS[0]?.description ?? '';

  /** The whole screen is loading or refused only when no card has anything else to say. */
  protected readonly page = computed<ScreenState>(() => {
    const screens = this.stores.map((store) => store.screen());
    if (this.stores.every((store) => store.current() === null)) {
      if (screens.every((screen) => screen.status === 'loading')) return { status: 'loading' };
      const [first] = screens;
      if (first?.status === 'failed' && screens.every((screen) => screen.status === 'failed')) {
        return { status: 'failed', error: first.error };
      }
    }
    return { status: 'ready' };
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    for (const store of this.stores) void store.load();
  }

  protected leave(): void {
    void this.router.navigateByUrl('/settings');
  }

  protected failureOf(store: SettingsStore) {
    const screen = store.screen();
    return screen.status === 'failed' ? screen.error : null;
  }

  protected revisionsTitle(name: string): string {
    return $localize`:@@console.sign-in-settings.revisions:${name}:provider: revisions`;
  }
}
