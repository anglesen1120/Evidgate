import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  InjectionToken,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { SessionStore } from '../../core/session/session.store';
import { ActiveSupportStore } from '../../features/settings/support-access/active-support.store';
import { isSettingsTabAvailable, SETTINGS_TABS } from '../../features/settings/settings-tabs';
import { AbsoluteTimeComponent } from '../../shared/time/absolute-time.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import type { ProductPhase } from '../nav/nav.models';
import { isPhaseActive } from '../nav/product-phase';

/** The phase test the tab's route guard applies; a spec replaces it to reach a later phase. */
export const SUPPORT_TAB_PHASE_REACHED = new InjectionToken<(phase: ProductPhase) => boolean>(
  'evidgate.support-tab-phase',
  { providedIn: 'root', factory: () => isPhaseActive },
);

const SUPPORT_TAB = SETTINGS_TABS.find((tab) => tab.id === 'support-access');

/**
 * Says that Evidgate support can currently access this organization. It cannot be dismissed. It
 * links to the support tab only in a build that serves that tab.
 */
@Component({
  selector: 'app-support-access-banner',
  imports: [AbsoluteTimeComponent, HlmButton, InlineFeedbackComponent, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    // The shell mounts this for support readers only, so the region exists before it has text.
    role: 'status',
    class: 'block min-w-0',
    // Out of the layout flow while empty, without leaving the accessibility tree.
    '[class.sr-only]': 'endsAt() === null',
  },
  template: `
    @if (endsAt(); as end) {
      <app-inline-feedback [tone]="'warning'" [announcement]="'off'" [title]="title">
        <p class="m-0">
          <span i18n="@@shell.support-banner.ends">Access ends</span>&ngsp;
          <app-absolute-time [value]="end" />
        </p>
        @if (linked()) {
          <a
            hlmBtn
            feedbackAction
            [variant]="'outline'"
            [size]="'sm'"
            class="h-auto max-w-full whitespace-normal"
            [routerLink]="['/orgs', store.orgId(), 'settings', 'support-access']"
            i18n="@@shell.support-banner.review"
            >Review support access</a
          >
        }
      </app-inline-feedback>
    }
  `,
})
export class SupportAccessBannerComponent {
  private readonly session = inject(SessionStore);
  private readonly phaseReached = inject(SUPPORT_TAB_PHASE_REACHED);
  protected readonly store = inject(ActiveSupportStore);
  protected readonly title = $localize`:@@shell.support-banner.title:Evidgate support has access to this organization`;
  protected readonly linked = computed(
    () =>
      SUPPORT_TAB !== undefined &&
      isSettingsTabAvailable(SUPPORT_TAB, (code) => this.session.has(code), this.phaseReached),
  );
  /** When the last of the open grants ends. */
  protected readonly endsAt = computed(() => {
    let latest: string | null = null;
    for (const grant of this.store.active()) {
      if (latest === null || Date.parse(grant.expires_at) > Date.parse(latest)) {
        latest = grant.expires_at;
      }
    }
    return latest;
  });

  constructor() {
    this.store.load();
  }
}
