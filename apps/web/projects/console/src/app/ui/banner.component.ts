// A state banner that can take focus on its heading, which the shared inline feedback cannot.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  input,
  viewChild,
} from '@angular/core';
import { HlmAlert, HlmAlertDescription, HlmAlertTitle } from '@evidgate/ui/alert';

export type BannerTone = 'info' | 'warning' | 'destructive' | 'success';

let banners = 0;

@Component({
  selector: 'ops-banner',
  imports: [HlmAlert, HlmAlertDescription, HlmAlertTitle],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section
      hlmAlert
      class="spartan-inline-feedback gap-x-0 gap-y-(--eg-space-3) rounded-(--eg-radius-md) border border-s-4 border-current border-s-current p-(--eg-space-5) wrap-anywhere"
      [attr.data-tone]="tone()"
      [attr.role]="announce()"
      [attr.aria-labelledby]="heading() ? headingId : null"
    >
      @if (heading(); as heading) {
        <h2
          #title
          hlmAlertTitle
          tabindex="-1"
          class="m-0 text-base focus:outline-[length:var(--eg-focus-width)] focus:outline-ring focus:outline-offset-[var(--eg-focus-offset)]"
          [id]="headingId"
        >
          {{ heading }}
        </h2>
      }
      <div hlmAlertDescription class="grid justify-items-start gap-(--eg-space-3) text-inherit">
        <ng-content />
      </div>
    </section>
  `,
})
export class BannerComponent {
  readonly heading = input<string>();
  readonly tone = input.required<BannerTone>();
  readonly announce = input<'status' | 'alert'>('alert');
  /** Moves focus to the heading once, when the banner appears. */
  readonly takesFocus = input(false);
  protected readonly headingId = `ops-banner-${banners++}`;
  private readonly title = viewChild<ElementRef<HTMLElement>>('title');

  constructor() {
    afterNextRender(() => {
      if (this.takesFocus()) this.title()?.nativeElement.focus();
    });
  }
}
