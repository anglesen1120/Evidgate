// Why an AI request cannot proceed: one sentence per blocking state, the server's own code, the
// server's wait, and a way out (manual authoring) that stays reachable in every state.
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  output,
  untracked,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmAlert, HlmAlertDescription } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';

import { createRetryAfterWait } from '../../../core/http/retry';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { authoringIntakeText } from '../authoring-intake-messages';
import { blockingText, type GenerationLocale } from './generation-messages';
import type { Blocking } from './generation-models';

@Component({
  selector: 'app-generation-blocked',
  imports: [RouterLink, HlmAlert, HlmAlertDescription, HlmButton, RetryAfterComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
  template: `
    <h2
      #heading
      data-stage-heading
      tabindex="-1"
      class="m-0 text-lg font-semibold"
      i18n="@@authoring.generation.blocked-title"
    >
      AI generation cannot proceed
    </h2>
    <div
      hlmAlert
      class="min-w-0 wrap-anywhere"
      data-generation-blocked
      [attr.data-kind]="blocking().kind"
    >
      <p hlmAlertDescription class="m-0">{{ sentence() }}</p>
      @if (reason(); as text) {
        <p hlmAlertDescription class="m-0">{{ text }}</p>
      }
    </div>
    @if (blocking().code; as code) {
      <dl class="m-0 grid gap-(--eg-space-1) text-sm">
        <dt class="text-muted-foreground" i18n="@@authoring.generation.server-code">Server code</dt>
        <dd class="m-0 wrap-anywhere">
          <code
            ><bdi>{{ code }}</bdi></code
          >
        </dd>
      </dl>
    }
    @if (blocking().retryAfterSeconds !== null && canRetry()) {
      <app-retry-after
        [kind]="limited() ? 'rate_limited' : 'unavailable'"
        [retryAfterSeconds]="blocking().retryAfterSeconds"
        [retryEligible]="wait.ready()"
        (retry)="retry.emit()"
      />
    }
    <div class="flex min-w-0 flex-wrap gap-(--eg-space-3)">
      <a
        hlmBtn
        [variant]="'outline'"
        class="min-h-(--eg-control-touch)"
        [routerLink]="manualRoute()"
        data-generation-manual
        i18n="@@authoring.generation.manual-authoring"
        >Manual authoring</a
      >
      @if (usageRoute(); as usage) {
        <a
          hlmBtn
          [variant]="'link'"
          class="min-h-(--eg-control-touch)"
          [routerLink]="usage"
          i18n="@@authoring.generation.usage-link"
          >Usage and AI credits</a
        >
      }
      @if (canRetry() && blocking().retryAfterSeconds === null) {
        <button
          hlmBtn
          type="button"
          [variant]="'outline'"
          class="min-h-(--eg-control-touch)"
          data-generation-reestimate
          (click)="retry.emit()"
          i18n="@@authoring.generation.estimate-again"
        >
          Estimate again
        </button>
      }
      <ng-content />
    </div>
  `,
})
export class GenerationBlockedComponent {
  private readonly injector = inject(Injector);
  private readonly heading = viewChild.required<ElementRef<HTMLHeadingElement>>('heading');
  protected readonly wait = createRetryAfterWait();

  readonly blocking = input.required<Blocking>();
  readonly locale = input.required<GenerationLocale>();
  readonly manualRoute = input.required<readonly string[]>();
  readonly usageRoute = input<readonly string[] | null>(null);
  readonly canRetry = input(false);
  readonly retry = output<void>();

  protected readonly sentence = computed(() => blockingText(this.blocking().kind, this.locale()));
  /** An intake code adds its catalogued reason, unless the state sentence already is that reason. */
  protected readonly reason = computed(() => {
    // The catalogued reason speaks of the request's own text, not of a stored role profile.
    if (this.blocking().kind.startsWith('profile_')) return undefined;
    const text = authoringIntakeText(this.blocking().code, this.locale());
    return text === this.sentence() ? undefined : text;
  });
  /** Both answers are a 429; every other wait is a busy service. */
  protected readonly limited = computed(() => {
    const { kind } = this.blocking();
    return kind === 'credits_exhausted' || kind === 'rate_limited';
  });

  constructor() {
    // A new blocking state restarts the server's wait and moves focus to its heading.
    effect(() => {
      const { retryAfterSeconds } = this.blocking();
      untracked(() => {
        this.wait.start(retryAfterSeconds);
        afterNextRender(() => this.heading().nativeElement.focus(), { injector: this.injector });
      });
    });
  }
}
