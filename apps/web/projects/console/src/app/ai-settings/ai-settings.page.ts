// The platform's AI settings: models and provider key, the daily spend cap, the stop switch and the
// revisions of both groups. Each card has its own store, so a refusal on one leaves the others usable.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { ActorComponent } from '../settings/actor.component';
import { CurrentValueFormComponent } from '../settings/current-value-form.component';
import { LoadFailureComponent } from '../settings/load-failure.component';
import { RevisionFactsComponent } from '../settings/revision-facts.component';
import { RevisionHistoryComponent } from '../settings/revision-history.component';
import { inForce } from '../settings/settings-group';
import { SettingsNoticesComponent } from '../settings/settings-notices.component';
import { createSettingsStore, type SettingsStore } from '../settings/settings.store';
import { BannerComponent } from '../ui/banner.component';
import { AiSwitchComponent } from './ai-switch.component';
import { AiStore } from './ai.store';
import { aiCapGroup, aiModelsGroup, CAP_FIELD, NO_CEILING } from './ai.groups';

@Component({
  selector: 'ops-ai-settings-page',
  imports: [
    ActorComponent,
    AiSwitchComponent,
    BannerComponent,
    CurrentValueFormComponent,
    LoadFailureComponent,
    LoadingPatternComponent,
    PageHeaderComponent,
    RevisionFactsComponent,
    RevisionHistoryComponent,
    SettingsNoticesComponent,
  ],
  providers: [AiStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ai-settings.page.html',
})
export class AiSettingsPage {
  private readonly router = inject(Router);
  protected readonly ai = inject(AiStore);
  protected readonly models = createSettingsStore(
    aiModelsGroup(() => this.ai.overview()?.models ?? []),
  );
  protected readonly cap = createSettingsStore(aiCapGroup());

  protected readonly title = $localize`:@@console.ai.title:AI settings`;
  protected readonly description = $localize`:@@console.ai.description:Platform-wide: applies to every organization.`;
  protected readonly stoppedHeading = $localize`:@@console.ai.stopped-title:AI is stopped platform-wide`;
  protected readonly restoredHeading = $localize`:@@console.ai.restored-title:AI restored`;
  protected readonly changedHeading = $localize`:@@console.ai.changed-title:The switch changed before your command`;
  protected readonly blockedHeading = $localize`:@@console.ai.cap-zero-title:AI calls are refused: the cap is 0`;
  protected readonly noCeilingHeading = $localize`:@@console.ai.no-ceiling-title:No daily ceiling`;

  /** What the ceiling in force means, which a bare 0 or an empty input does not say. */
  protected readonly ceiling = computed(() => {
    const value = inForce(this.cap.current()?.view, CAP_FIELD);
    if (value === 0) return 'blocked';
    // The server applies no ceiling only while no paid provider is installed.
    return typeof value === 'number' && value >= NO_CEILING ? 'none' : null;
  });
  protected readonly sections = computed(() => [
    {
      store: this.models,
      heading: $localize`:@@console.ai.model-revisions:Model and key revisions`,
    },
    { store: this.cap, heading: $localize`:@@console.ai.cap-revisions:Spend cap revisions` },
  ]);

  constructor() {
    this.load();
  }

  protected load(): void {
    void this.ai.load();
    void this.models.load();
    void this.cap.load();
  }

  protected leave(): void {
    void this.router.navigateByUrl('/settings');
  }

  protected failureOf(store: SettingsStore) {
    const screen = store.screen();
    return screen.status === 'failed' ? screen.error : null;
  }

  protected shown(text: string): string {
    return escapeFormatChars(text);
  }
}
