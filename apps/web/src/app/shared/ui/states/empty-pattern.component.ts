import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon, type HlmIconName } from '@evidgate/ui/icon';
import { HlmCard, HlmCardDescription, HlmCardTitle } from '@evidgate/ui/card';

@Component({
  selector: 'app-empty-pattern',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmIcon, NgTemplateOutlet, HlmButton, HlmCard, HlmCardDescription, HlmCardTitle],
  host: { class: 'block min-w-0' },
  template: `
    @if (bare()) {
      <section
        class="state-panel state-panel--empty state-panel--bare grid min-w-0 justify-items-start gap-(--eg-space-3) wrap-anywhere"
        [class.state-panel--page]="page()"
      >
        <ng-container [ngTemplateOutlet]="content" />
      </section>
    } @else {
      <section
        hlmCard
        class="state-panel state-panel--empty min-w-0 items-start gap-(--eg-space-3) p-(--eg-space-7) text-start wrap-anywhere"
        [class.state-panel--page]="page()"
      >
        <ng-container [ngTemplateOutlet]="content" />
      </section>
    }
    <ng-template #content>
      <hlm-icon [name]="icon()" class="size-(--eg-space-6) text-(--eg-accent)" />
      @switch (headingLevel()) {
        @case (3) {
          <h3 hlmCardTitle class="state-panel__title m-0" [textContent]="title()"></h3>
        }
        @case (4) {
          <h4 hlmCardTitle class="state-panel__title m-0" [textContent]="title()"></h4>
        }
        @default {
          <h2 hlmCardTitle class="state-panel__title m-0" [textContent]="title()"></h2>
        }
      }
      @if (description(); as description) {
        <p
          hlmCardDescription
          class="state-panel__description m-0 max-w-prose text-sm"
          [textContent]="description"
        ></p>
      }
      @if (actionLabel(); as actionLabel) {
        @if (actionHref(); as actionHref) {
          <a
            hlmBtn
            class="state-panel__action state-panel__action--primary max-w-full whitespace-normal"
            [href]="actionHref"
          >
            {{ actionLabel }}
          </a>
        } @else {
          <button
            hlmBtn
            class="state-panel__action state-panel__action--primary max-w-full whitespace-normal"
            type="button"
            (click)="action.emit()"
          >
            {{ actionLabel }}
          </button>
        }
      }
    </ng-template>
  `,
  // Inside a card the message is body text; only a page that has nothing else gives it a title.
  styles: `
    .state-panel__title {
      font: var(--eg-weight-regular) var(--eg-text-sm) / var(--eg-leading-sm) var(--eg-font-body);
      letter-spacing: normal;
    }
    .state-panel--page .state-panel__title {
      font: var(--eg-weight-semibold) var(--eg-title-section) / var(--eg-title-section-leading)
        var(--eg-font-display);
    }
  `,
})
export class EmptyPatternComponent {
  /** Contextual copy is localized by the caller; no domain result is inferred here. */
  readonly title = input.required<string>();
  readonly icon = input<HlmIconName>('lucideInbox');
  readonly description = input<string | undefined>();
  /** The containing card owns its border and inset when this is true. */
  readonly bare = input(false);
  /** True when the panel is the whole page rather than one card among others. */
  readonly page = input(false);
  /** One below the heading of the section that holds the panel; 2 when it stands alone. */
  readonly headingLevel = input<2 | 3 | 4>(2);
  readonly actionLabel = input<string | undefined>();
  readonly actionHref = input<string | undefined>();
  readonly action = output<void>();
}
