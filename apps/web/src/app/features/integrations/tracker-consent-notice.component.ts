import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import {
  InlineFeedbackComponent,
  type InlineFeedbackTone,
} from '../../shared/ui/states/inline-feedback.component';
import type { TrackerConsentNotice } from './tracker-connections.store';
import { TRACKER_CONSENT_COPY, TRACKER_PROVIDER_NAMES } from './tracker-page.copy';

const TONES: Readonly<Record<TrackerConsentNotice['variant'], InlineFeedbackTone>> = {
  connected: 'success',
  unconfirmed: 'warning',
  cancelled: 'info',
  failed: 'destructive',
};

/** The one-time answer to coming back from a consent screen; the page announces its title. */
@Component({
  selector: 'app-tracker-consent-notice',
  imports: [InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `<app-inline-feedback
    [attr.data-variant]="notice().variant"
    [tone]="tone()"
    [title]="title()"
    [description]="description()"
    [announcement]="'off'"
  />`,
})
export class TrackerConsentNoticeComponent {
  readonly notice = input.required<TrackerConsentNotice>();
  readonly canWrite = input.required<boolean>();

  private readonly name = computed(() => TRACKER_PROVIDER_NAMES[this.notice().provider]);
  protected readonly tone = computed(() => TONES[this.notice().variant]);
  protected readonly title = computed(() =>
    TRACKER_CONSENT_COPY[this.notice().variant].title(this.name()),
  );
  protected readonly description = computed(() => {
    const variant = this.notice().variant;
    if (variant === 'connected' && !this.canWrite()) return undefined;
    return TRACKER_CONSENT_COPY[variant].description(this.name());
  });
}
