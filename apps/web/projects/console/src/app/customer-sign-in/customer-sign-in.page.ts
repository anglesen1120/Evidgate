// How customers sign in, and the mail that carries the sign-in links: one card per settings group,
// then each group's revisions. Every card has its own store, so a draft, a refusal or a conflict on
// one leaves the others as they were.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';

import { LoadFailureComponent } from '../settings/load-failure.component';
import { RevisionFactsComponent } from '../settings/revision-facts.component';
import { RevisionHistoryComponent } from '../settings/revision-history.component';
import { SettingsNoticesComponent } from '../settings/settings-notices.component';
import { createSettingsStore, type ScreenState } from '../settings/settings.store';
import { GroupCardComponent } from './group-card.component';
import { MAGIC_LINK_GROUP } from './magic-link.group';
import { MailTestComponent } from './mail-test.component';
import { MAIL_GROUP } from './mail.group';
import { SIGN_IN_GROUPS } from './sign-in.groups';

@Component({
  selector: 'ops-customer-sign-in-page',
  imports: [
    GroupCardComponent,
    LoadFailureComponent,
    LoadingPatternComponent,
    MailTestComponent,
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
  protected readonly providers = SIGN_IN_GROUPS.map((group) => createSettingsStore(group));
  protected readonly magicLink = createSettingsStore(MAGIC_LINK_GROUP);
  protected readonly mail = createSettingsStore(MAIL_GROUP);
  protected readonly stores = [...this.providers, this.magicLink, this.mail];

  protected readonly title = $localize`:@@console.sign-in-settings.heading:Customer sign-in and mail`;
  protected readonly description = SIGN_IN_GROUPS[0]?.description ?? '';

  /** Until one group has a value: loading while any read is out, refused when all of them failed. */
  protected readonly page = computed<ScreenState>(() => {
    const screens = this.stores.map((store) => store.screen());
    if (this.stores.every((store) => store.current() === null)) {
      if (screens.some((screen) => screen.status === 'loading')) return { status: 'loading' };
      const [first] = screens;
      if (first?.status === 'failed' && screens.every((screen) => screen.status === 'failed')) {
        return { status: 'failed', error: first.error };
      }
    }
    return { status: 'ready' };
  });

  /** A test is offered once there are settings to send under, unless the screen refused them. */
  protected readonly canTest = computed(
    () => this.mail.current() !== null && this.mail.screen().status !== 'failed',
  );

  constructor() {
    this.load();
  }

  protected load(): void {
    for (const store of this.stores) void store.load();
  }

  protected leave(): void {
    void this.router.navigateByUrl('/settings');
  }

  protected revisionsTitle(name: string): string {
    return $localize`:@@console.sign-in-settings.revisions:${name}:provider: revisions`;
  }
}
