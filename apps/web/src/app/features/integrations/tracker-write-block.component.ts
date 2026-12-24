import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  input,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import type { TrackerProviderId } from '../../core/data/tracker-data.service';
import { RetryAfterComponent } from '../../shared/ui/conflict';
import { DesktopMutationDirective } from '../../shared/ui/narrow/desktop-mutation.directive';
import { SectionHeaderComponent } from '../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { TRACKER_PAGE_COPY, TRACKER_WRITE_COPY } from './tracker-page.copy';
import { TRACKER_PROVIDER_NAMES } from './tracker-work.copy';
import { TrackerWriteStore, type TrackerWriteFailure } from './tracker-write.store';

/** The words of a refused allow that has no panel of its own; the card shows and the page says it. */
export function writeFailureText(
  provider: TrackerProviderId,
  failure: TrackerWriteFailure,
): string {
  const name = TRACKER_PROVIDER_NAMES[provider];
  switch (failure.kind) {
    case 'reauth_required':
      return TRACKER_WRITE_COPY.reauthRequired(name);
    case 'provider_unavailable':
      return TRACKER_PAGE_COPY.notSetUp(name);
    case 'forbidden':
      return TRACKER_WRITE_COPY.forbidden;
    case 'unknown':
      return TRACKER_WRITE_COPY.unknown(name, failure.requestId);
    case 'throttled':
      return '';
    case 'failed':
      return TRACKER_PAGE_COPY.openFailed(name);
  }
}

/**
 * Whether Evidgate may create issues through an active connection, what a filing sends, and the two
 * controls that change it. Readers and narrow screens get the status and the disclosure only.
 */
@Component({
  selector: 'app-tracker-write-block',
  imports: [
    HlmButton,
    InlineFeedbackComponent,
    RetryAfterComponent,
    DesktopMutationDirective,
    SectionHeaderComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3) border-t border-border pt-(--eg-space-4)' },
  template: `
    <app-section-header [title]="copy.heading" [headingLevel]="3" [size]="'subsection'" />
    <p class="m-0 text-sm" data-tracker-write-state>
      {{ allowed() ? copy.on : copy.off(name()) }}
    </p>
    <p class="m-0 text-sm text-muted-foreground" data-tracker-disclosure [id]="disclosureId()">
      {{ copy.disclosure(name()) }}
    </p>
    @if (canWrite()) {
      <div *appDesktopMutation class="grid min-w-0 justify-items-start gap-(--eg-space-3)">
        @if (allowed()) {
          <button
            hlmBtn
            type="button"
            data-tracker-withdraw
            [attr.aria-haspopup]="'dialog'"
            [variant]="'outline'"
            class="h-auto min-h-(--eg-control-touch) max-w-full whitespace-normal"
            (click)="store.openWithdraw(provider())"
          >
            {{ copy.withdraw }}
          </button>
        } @else {
          <button
            #allowButton
            hlmBtn
            type="button"
            data-tracker-allow
            [variant]="'outline'"
            class="h-auto min-h-(--eg-control-touch) max-w-full whitespace-normal"
            [attr.aria-describedby]="disclosureId()"
            [attr.aria-disabled]="view().busy || !view().retryReady"
            [attr.aria-busy]="view().busy"
            (click)="store.allow(provider())"
          >
            {{ view().busy ? page.opening(name()) : copy.allow }}
          </button>
          @if (view().failure; as failure) {
            <div class="w-full min-w-0" [attr.data-tracker-write-failure]="failure.kind">
              @if (failure.kind === 'throttled') {
                <app-retry-after
                  [kind]="'rate_limited'"
                  [retryAfterSeconds]="failure.retryAfterSeconds"
                  [retryEligible]="view().retryReady"
                  [busy]="view().busy"
                  (retry)="retry()"
                />
              } @else {
                <app-inline-feedback
                  [tone]="
                    failure.kind === 'reauth_required' || failure.kind === 'provider_unavailable'
                      ? 'warning'
                      : 'destructive'
                  "
                  [title]="failureText(provider(), failure)"
                  [announcement]="'off'"
                />
              }
            </div>
          }
        }
      </div>
    }
  `,
})
export class TrackerWriteBlockComponent {
  protected readonly store = inject(TrackerWriteStore);
  private readonly allowButton = viewChild<ElementRef<HTMLElement>>('allowButton');

  readonly provider = input.required<TrackerProviderId>();
  /** The connection holds write consent. */
  readonly allowed = input.required<boolean>();
  readonly canWrite = input.required<boolean>();

  protected readonly copy = TRACKER_WRITE_COPY;
  protected readonly page = TRACKER_PAGE_COPY;
  protected readonly name = computed(() => TRACKER_PROVIDER_NAMES[this.provider()]);
  protected readonly disclosureId = computed(() => `tracker-${this.provider()}-write-disclosure`);
  protected readonly view = computed(() => this.store.states()[this.provider()]);

  protected readonly failureText = writeFailureText;

  /** The Retry panel unmounts while the request runs; Allow stays, so focus moves there. */
  protected retry(): void {
    this.allowButton()?.nativeElement.focus();
    void this.store.retry(this.provider());
  }
}
