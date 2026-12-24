import { DOCUMENT } from '@angular/common';
import { Directive, ElementRef, inject } from '@angular/core';

/** Room for the focus ring between a revealed control and the bar. */
const GAP = 8;

/**
 * Scrolls a focused control of the case column out from under the sticky result bar. The browser
 * treats what the bar covers as visible, so its own focus scroll leaves the control there.
 */
@Directive({
  selector: '[appClearOfResultBar]',
  host: { '(focusin)': 'reveal($event.target)' },
})
export class ClearOfResultBarDirective {
  private readonly column = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly document = inject(DOCUMENT);

  protected reveal(target: EventTarget | null): void {
    const view = this.document.defaultView;
    // After the browser's own focus scroll.
    view?.requestAnimationFrame(() => {
      const bar = this.column.querySelector<HTMLElement>('[data-bar]');
      if (!bar || !(target instanceof view.HTMLElement) || bar.contains(target)) return;
      if (target !== this.document.activeElement) return;
      if (view.getComputedStyle(bar).position !== 'sticky') return;
      const box = target.getBoundingClientRect();
      const hidden = box.bottom - bar.getBoundingClientRect().top;
      // A pressed button must not move under the pointer before its click lands.
      if (hidden <= 0 || !target.matches(':focus-visible')) return;
      // The control's top stays below the shell's sticky topbar.
      const room =
        box.top - (Number.parseFloat(view.getComputedStyle(target).scrollMarginTop) || 0);
      view.scrollBy({ top: Math.max(0, Math.min(hidden + GAP, room)), behavior: 'instant' });
    });
  }
}
