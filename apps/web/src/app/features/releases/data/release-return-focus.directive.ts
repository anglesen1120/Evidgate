import {
  afterNextRender,
  DestroyRef,
  Directive,
  ElementRef,
  inject,
  Injector,
  input,
} from '@angular/core';

/**
 * Keys of the links the visitor activated, innermost last, kept across the navigation that
 * follows. Module scope on purpose: the link that gains focus again is a different component
 * instance on a different route, so no instance can hold the memory for it. A stack, because
 * walking Back from a bound run passes the release again before reaching the list.
 */
const returnKeys: string[] = [];

/** For a list that shows other rows now: no earlier link may take focus again. */
export function clearReleaseReturnFocus(): void {
  returnKeys.length = 0;
}

/**
 * Returns focus to a link after navigation, on a host that is rendered again with the same key.
 * The focus lands after the shell's own focus-to-<main> handoff: the shell focuses `<main>` in an
 * `afterNextRender` hook, so this defers one macrotask past the render flush.
 */
@Directive({ selector: '[appReleaseReturnFocus]', host: { '(click)': 'remember($event)' } })
export class ReleaseReturnFocusDirective {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  readonly returnKey = input.required<string>({ alias: 'appReleaseReturnFocus' });
  private pending: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    afterNextRender(
      () => {
        if (!returnKeys.includes(this.returnKey())) return;
        this.pending = setTimeout(() => this.takeFocus());
      },
      { injector: this.injector },
    );
    this.destroyRef.onDestroy(() => clearTimeout(this.pending));
  }

  /**
   * The key is spent only here: a table that turns into records replaces its links before the
   * deferred focus, and the link that replaces this one must still find the key.
   */
  private takeFocus(): void {
    const index = returnKeys.indexOf(this.returnKey());
    if (index === -1) return;
    // Cut the stack from the matched key on: everything above it was reached from it and is
    // already behind this screen, so a later Back must not match it again.
    returnKeys.length = index;
    this.host.nativeElement.focus({ preventScroll: true });
  }

  /** Enter on a link is a plain click too; a modified one opens elsewhere and this screen stays. */
  remember(event: MouseEvent): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
      return;
    }
    const key = this.returnKey();
    const earlier = returnKeys.indexOf(key);
    if (earlier !== -1) returnKeys.splice(earlier, 1);
    returnKeys.push(key);
  }
}
