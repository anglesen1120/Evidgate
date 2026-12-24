// Shell commands the user runs elsewhere: a selectable block and a copy button. The text is the
// caller's; it never carries a secret.

import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  input,
  signal,
  viewChild,
  type ElementRef,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

@Component({
  selector: 'app-command-snippet',
  imports: [HlmButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  // `contents` keeps the three parts as direct children of the caller's card layout.
  host: { class: 'contents' },
  template: `
    <pre
      #snippetControl
      class="m-0 min-w-0 max-w-full rounded-(--eg-radius-md) border border-border bg-muted p-(--eg-space-4) font-mono text-xs whitespace-pre-wrap wrap-anywhere text-foreground focus-visible:outline-solid focus-visible:outline-(length:--eg-focus-width) focus-visible:outline-ring focus-visible:outline-offset-(--eg-focus-offset)"
      tabindex="0"
      [attr.aria-labelledby]="labelledBy()"
      [attr.aria-describedby]="describedBy()"
    ><code [attr.data-testid]="testId() + '-snippet'">{{ snippet() }}</code></pre>
    <div class="flex flex-wrap justify-end gap-(--eg-space-3)">
      <button
        type="button"
        hlmBtn
        [variant]="outlineVariant"
        class="max-w-full whitespace-normal aria-disabled:cursor-default aria-disabled:border-border aria-disabled:bg-muted aria-disabled:text-muted-foreground"
        [attr.data-testid]="testId() + '-copy'"
        [attr.aria-disabled]="copying()"
        [attr.aria-busy]="copying()"
        (click)="copy()"
      >
        {{ copyLabel() }}
      </button>
    </div>
    <p
      class="m-0 text-sm text-muted-foreground"
      [class.sr-only]="!copyStatus()"
      [attr.data-testid]="testId() + '-copy-status'"
      role="status"
      [attr.aria-live]="'polite'"
      aria-atomic="true"
    >
      {{ copyStatus() }}
    </p>
  `,
})
export class CommandSnippetComponent {
  private readonly destroyRef = inject(DestroyRef);

  /** Prefix of the `-snippet`, `-copy` and `-copy-status` test ids. */
  readonly testId = input.required<string>();
  readonly snippet = input.required<string>();
  readonly copyLabel = input.required<string>();
  readonly copiedMessage = input.required<string>();
  readonly failedMessage = input.required<string>();
  readonly labelledBy = input.required<string>();
  readonly describedBy = input.required<string>();

  protected readonly outlineVariant = 'outline';
  protected readonly copying = signal(false);
  protected readonly copyStatus = signal('');
  private readonly snippetControl = viewChild<ElementRef<HTMLElement>>('snippetControl');
  private attempt = 0;

  constructor() {
    effect(() => {
      this.snippet();
      this.attempt++;
      this.copying.set(false);
      this.copyStatus.set('');
    });
  }

  protected async copy(): Promise<void> {
    if (this.copying()) return;
    const attempt = ++this.attempt;
    const snippet = this.snippet();
    const stale = (): boolean =>
      this.destroyRef.destroyed || attempt !== this.attempt || snippet !== this.snippet();
    this.copying.set(true);
    this.copyStatus.set('');
    try {
      await navigator.clipboard.writeText(snippet);
      if (stale()) return;
      this.copyStatus.set(this.copiedMessage());
    } catch {
      if (stale()) return;
      this.snippetControl()?.nativeElement.focus();
      this.copyStatus.set(this.failedMessage());
    } finally {
      if (!this.destroyRef.destroyed && attempt === this.attempt) this.copying.set(false);
    }
  }
}
