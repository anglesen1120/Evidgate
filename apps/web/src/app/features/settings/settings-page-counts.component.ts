import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, type TemplateRef, input } from '@angular/core';
import { HlmIcon } from '@evidgate/ui/icon';
import { NumberValueComponent } from '../../shared/ui/values/number-value.component';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';
import type { NavIconName } from '../../shell/nav/nav.models';

export interface SettingsPageCount {
  readonly label: string;
  readonly icon?: NavIconName | 'clock';
  readonly hint?: string;
  /** A string is shown as written (for example a scope name or a fixed bound). */
  readonly value?: number | string;
  /** Replaces `value` with richer content, such as a copyable identifier. */
  readonly content?: TemplateRef<unknown>;
  /** A bar under the hint; `label` is its accessible name. */
  readonly meter?: { readonly value: number; readonly maximum: number; readonly label: string };
}

/** The joined settings KPI strip: one row when it has room, two columns below 56rem. */
@Component({
  selector: 'app-settings-page-counts',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmIcon, NgTemplateOutlet, NumberValueComponent, ShellIconComponent],
  host: { class: '@container block min-w-0' },
  template: `
    <dl
      class="m-0 grid min-w-0 grid-cols-2 gap-px overflow-hidden rounded-lg border border-border bg-border @4xl:auto-cols-fr @4xl:grid-flow-col @4xl:grid-cols-none"
    >
      @for (metric of metrics(); track metric.label; let first = $first) {
        <div
          class="grid min-w-0 content-start gap-3 bg-card p-(--eg-space-5) md:p-(--eg-space-6) @max-4xl:last:odd:col-span-2"
          data-page-count
        >
          <dt class="flex min-w-0 items-center gap-2 font-semibold wrap-anywhere">
            @if (metric.icon; as icon) {
              <span
                class="grid size-7 shrink-0 place-items-center rounded-md"
                [class]="
                  first
                    ? 'bg-(--eg-accent-soft) text-(--eg-accent)'
                    : 'bg-(--eg-neutral-bg) text-(--eg-neutral-fg)'
                "
              >
                @if (icon === 'clock') {
                  <hlm-icon [name]="'lucideClock'" class="size-4" />
                } @else {
                  <app-shell-icon [name]="icon" />
                }
              </span>
            }
            {{ metric.label }}
          </dt>
          <dd class="m-0 grid gap-1">
            @if (metric.content; as content) {
              <ng-container [ngTemplateOutlet]="content" />
            } @else if (typeof metric.value === 'string') {
              <!-- A word such as "Organization" does not fit a half-width cell at the figure size. -->
              <span
                class="font-(family-name:--eg-font-display) text-lg font-bold wrap-anywhere @sm:text-2xl"
                >{{ metric.value }}</span
              >
            } @else {
              <app-number-value
                class="font-(family-name:--eg-font-display) text-2xl font-bold"
                [value]="metric.value"
              />
            }
            <span class="text-xs text-muted-foreground">{{ metric.hint ?? onThisPage }}</span>
            @if (metric.meter; as meter) {
              <meter
                class="h-(--eg-space-4) w-full accent-primary"
                min="0"
                [max]="meter.maximum"
                [value]="meter.value"
                [attr.aria-label]="meter.label"
              ></meter>
            }
          </dd>
        </div>
      }
    </dl>
  `,
})
export class SettingsPageCountsComponent {
  readonly metrics = input.required<readonly SettingsPageCount[]>();
  protected readonly onThisPage = $localize`:@@settings.count-on-page:On this page`;
}
