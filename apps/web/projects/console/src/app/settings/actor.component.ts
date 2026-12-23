import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

/** Who wrote a revision. The console has only the id; `null` is the server's own first read. */
@Component({
  selector: 'ops-actor',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (id() === null) {
      <span i18n="@@console.actor.system">System (first read)</span>
    } @else {
      @if (labelled()) {
        <span class="me-(--eg-space-2) font-semibold" i18n="@@console.shell.operator"
          >Operator</span
        >
      }
      <code class="wrap-anywhere" [title]="shown()"
        ><bdi>{{ short() ? tail() : shown() }}</bdi></code
      >
    }
  `,
})
export class ActorComponent {
  readonly id = input.required<string | null>();
  readonly short = input(false);
  readonly labelled = input(false);
  protected readonly shown = computed(() => escapeFormatChars(this.id() ?? ''));
  protected readonly tail = computed(() => `…${escapeFormatChars((this.id() ?? '').slice(-4))}`);
}
