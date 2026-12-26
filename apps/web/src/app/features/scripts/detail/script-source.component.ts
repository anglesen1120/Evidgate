import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  input,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import type { ApiError } from '../../../core/http/api-error';
import { retryReady } from '../../../shared/time/retry-ready';
import { InlineFeedbackComponent } from '../../../shared/ui/states';
import { escapeInvisibleChars } from '../../../shared/ui/values/ref-name-display';
import type { ScriptSource, ScriptSourceStatus } from '../data/script-detail.store';
import { SCRIPT_DIALOG_COPY, SCRIPT_OUTCOME_COPY } from '../view/script-copy';

/**
 * The stored script text, read only when asked. It is untrusted generated code: it reaches the page
 * as text, with invisible and control characters written out, and is never linked or interpreted.
 */
@Component({
  selector: 'app-script-source',
  imports: [HlmButton, InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)', 'data-source': '' },
  template: `
    <h3 class="m-0 text-base font-semibold">{{ copy.sourceHeading }}</h3>
    <p class="m-0 max-w-prose text-sm text-muted-foreground">{{ copy.sourceHelp }}</p>
    <button
      #toggleButton
      hlmBtn
      type="button"
      data-source-toggle
      class="justify-self-start max-md:min-h-(--eg-control-touch)"
      [variant]="'outline'"
      [attr.aria-expanded]="status() === 'shown'"
      [attr.aria-busy]="status() === 'loading'"
      (click)="toggle()"
    >
      {{ status() === 'shown' ? copy.hideSource : copy.showSource }}
    </button>
    <p class="m-0 text-sm text-muted-foreground empty:hidden" role="status">
      {{ status() === 'loading' ? copy.sourceLoading : '' }}
    </p>
    @if (status() === 'error') {
      <app-inline-feedback
        data-source-error
        [tone]="'destructive'"
        [title]="copy.sourceFailed"
        [description]="error()?.message"
        [actionLabel]="copy.sourceRetry"
        [actionDisabled]="!ready()"
        (action)="show.emit()"
      >
        @if (error()?.requestId; as requestId) {
          <p class="m-0 text-xs" data-request-id>
            {{ requestIdLabel }}: <code>{{ requestId }}</code>
          </p>
        }
      </app-inline-feedback>
    }
    @if (source(); as shown) {
      <p class="m-0 text-xs text-muted-foreground">
        {{ copy.sourceHash }}: <code class="wrap-anywhere">{{ shown.contentHash }}</code>
      </p>
      @if (!current()) {
        <app-inline-feedback
          data-source-stale
          [tone]="'warning'"
          [title]="copy.sourceStale"
          [description]="copy.sourceStaleText"
          [actionLabel]="copy.reload"
          (action)="reloadScript()"
        />
      }
      <pre
        class="m-0 max-h-[50dvh] min-w-0 overflow-auto rounded-md border border-border bg-muted p-(--eg-space-4) text-xs focus-visible:outline-[length:var(--eg-focus-width)] focus-visible:outline-solid focus-visible:outline-ring focus-visible:outline-offset-[var(--eg-focus-offset)]"
        role="region"
        tabindex="0"
        data-source-text
        [attr.aria-label]="copy.sourceHeading"
      ><code dir="ltr">{{ text() }}</code></pre>
    }
  `,
})
export class ScriptSourceComponent {
  readonly status = input.required<ScriptSourceStatus>();
  readonly source = input.required<ScriptSource | null>();
  readonly error = input.required<ApiError | null>();
  readonly current = input.required<boolean>();
  readonly show = output<void>();
  readonly hide = output<void>();
  readonly reload = output<void>();

  protected readonly copy = SCRIPT_DIALOG_COPY;
  protected readonly requestIdLabel = SCRIPT_OUTCOME_COPY.requestId;
  protected readonly ready = retryReady(this.error);
  protected readonly text = computed(() => escapeInvisibleChars(this.source()?.text ?? '', true));

  private readonly toggleButton = viewChild.required<ElementRef<HTMLButtonElement>>('toggleButton');

  protected toggle(): void {
    if (this.status() === 'shown') this.hide.emit();
    else this.show.emit();
  }

  /** The reload closes the source and takes its notice away, so focus moves to what stays. */
  protected reloadScript(): void {
    this.toggleButton().nativeElement.focus();
    this.reload.emit();
  }
}
