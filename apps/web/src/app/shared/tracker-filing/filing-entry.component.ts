import { ChangeDetectionStrategy, Component, computed, inject, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { SessionStore } from '../../core/session/session.store';
import { FilingAvailabilityStore } from './filing-availability.store';
import { RetryAfterComponent } from '../ui/conflict';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import { InlineFeedbackComponent } from '../ui/states/inline-feedback.component';
import { FILING_COPY } from './filing.copy';
import { trackerPageCommands } from './tracker-page-commands';

/**
 * What stands under a failed result for a member who may file: the button, or the reason there is
 * none. The host provides `FilingAvailabilityStore` and has it loaded.
 */
@Component({
  selector: 'app-filing-entry',
  imports: [HlmButton, InlineFeedbackComponent, RetryAfterComponent, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 empty:hidden' },
  template: `
    @if (availability.permitted()) {
      @switch (availability.status()) {
        @case ('loading') {
          <p
            class="m-0 flex min-h-(--eg-control-touch) items-center text-sm text-muted-foreground"
            role="status"
            data-filing-checking
          >
            {{ copy.checking }}
          </p>
        }
        @case ('error') {
          <div class="grid min-w-0 gap-(--eg-space-3)" data-filing-check-failed>
            @if (retryLater(); as failure) {
              <app-retry-after
                [kind]="failure.kind === 'unavailable' ? 'unavailable' : 'rate_limited'"
                [retryAfterSeconds]="failure.retryAfterSeconds"
                [retryEligible]="availability.retryReady()"
                [requestId]="failure.requestId"
                (retry)="availability.retry()"
              />
              <app-inline-feedback [tone]="'destructive'" [title]="copy.checkFailed" />
            } @else {
              <app-inline-feedback
                [tone]="'destructive'"
                [title]="copy.checkFailed"
                [actionLabel]="copy.tryAgain"
                [actionDisabled]="!availability.retryReady()"
                (action)="availability.retry()"
              />
            }
          </div>
        }
        @default {
          @if (availability.connections().length === 0) {
            <p class="m-0 text-sm text-muted-foreground" data-filing-no-connection>
              @if (integrations(); as link) {
                {{ copy.noConnection }}
                <a hlmBtn [variant]="'link'" class="h-auto p-0" [routerLink]="link">{{
                  copy.openIntegrations
                }}</a>
              } @else {
                {{ copy.noConnectionNoAccess }}
              }
            </p>
          } @else if (!viewport.canMutate()) {
            <p class="m-0 text-sm text-muted-foreground" data-filing-wider>
              {{ copy.widerToFile }}
            </p>
          } @else {
            <button
              #opener
              hlmBtn
              type="button"
              data-file-bug
              [attr.aria-haspopup]="'dialog'"
              [variant]="'outline'"
              class="max-md:min-h-(--eg-control-touch)"
              (click)="file.emit(opener)"
            >
              {{ copy.title }}
            </button>
          }
        }
      }
    }
  `,
})
export class FilingEntryComponent {
  protected readonly availability = inject(FilingAvailabilityStore);
  protected readonly viewport = inject(NarrowMutationPolicy);
  private readonly session = inject(SessionStore);

  /** The button that was pressed, so the dialog can give focus back to it. */
  readonly file = output<HTMLElement>();

  /** A 429, or a 503 that names its wait, speaks through `app-retry-after` instead of the button. */
  protected readonly retryLater = computed(() => {
    const failure = this.availability.failure();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });
  protected readonly copy = FILING_COPY;
  protected readonly integrations = computed(() =>
    trackerPageCommands(this.availability, this.session),
  );
}
