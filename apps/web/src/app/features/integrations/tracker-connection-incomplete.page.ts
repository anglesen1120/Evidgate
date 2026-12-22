import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';
import { TRACKER_INCOMPLETE_COPY } from './tracker-page.copy';

/**
 * Where an unusable consent callback lands. It is outside the shell, asks nothing of the server and
 * says the same whatever the cause, so it discloses nothing about the request.
 */
@Component({
  selector: 'app-tracker-connection-incomplete-page',
  imports: [RouterLink, HlmButton, HlmCard, HlmCardHeader, HlmCardTitle, HlmCardContent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `<main
    id="main-content"
    class="box-border grid min-h-dvh min-w-0 place-items-center bg-background px-(--eg-space-4) py-(--eg-space-8) font-sans text-foreground"
    aria-labelledby="tracker-incomplete-heading"
  >
    <article hlmCard class="box-border w-full max-w-md gap-0 py-0 wrap-anywhere">
      <header hlmCardHeader class="p-(--eg-space-5) pb-0 sm:p-(--eg-space-7) sm:pb-0">
        <h1 hlmCardTitle [size]="'page'" id="tracker-incomplete-heading">{{ copy.heading }}</h1>
      </header>
      <div hlmCardContent class="grid gap-(--eg-space-5) p-(--eg-space-5) sm:p-(--eg-space-7)">
        <p class="m-0 text-sm text-muted-foreground">{{ copy.text }}</p>
        <a
          hlmBtn
          [variant]="'outline'"
          class="h-auto min-h-(--eg-control-touch) w-fit max-w-full whitespace-normal"
          routerLink="/"
          >{{ copy.link }}</a
        >
      </div>
    </article>
  </main>`,
})
export class TrackerConnectionIncompletePage {
  protected readonly copy = TRACKER_INCOMPLETE_COPY;
}
