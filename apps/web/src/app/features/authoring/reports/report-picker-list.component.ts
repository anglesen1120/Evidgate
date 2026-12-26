import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmIcon } from '@evidgate/ui/icon';
import type { PickerItem } from './report-picker-items';
import { collapseLabel, expandLabel, REPORT_PICKER_COPY } from './report-picker.copy';

export interface PickerCheck {
  readonly id: string;
  readonly checked: boolean;
}

/** One level of the picker; a nested native list, so Tab order is the reading order. */
@Component({
  selector: 'app-report-picker-list',
  imports: [HlmButton, HlmCheckbox, HlmIcon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <ul
      class="m-0 grid min-w-0 list-none gap-(--eg-space-1) p-0"
      [class.ps-(--eg-space-5)]="depth() > 0 && depth() < 5"
    >
      @for (item of items(); track item.id) {
        <li class="min-w-0">
          <div class="flex min-w-0 items-center gap-(--eg-space-2)">
            @if (item.expandable) {
              <button
                hlmBtn
                type="button"
                [variant]="'ghost'"
                [size]="'icon'"
                class="shrink-0"
                [attr.data-expand]="item.id"
                [attr.aria-expanded]="item.expanded"
                [attr.aria-label]="item.expanded ? collapse(item.title) : expand(item.title)"
                (click)="expandedChange.emit(item.id)"
              >
                <hlm-icon [name]="item.expanded ? 'lucideChevronDown' : 'lucideChevronRight'" />
              </button>
            } @else {
              <span
                aria-hidden="true"
                class="w-(--eg-control-md) shrink-0 max-md:w-(--eg-control-touch) pointer-coarse:w-(--eg-control-touch)"
              ></span>
            }
            <label
              class="flex min-h-(--eg-control-touch) min-w-0 flex-1 items-center gap-(--eg-space-3)"
              [for]="'report-pick-' + item.id"
            >
              <hlm-checkbox
                [inputId]="'report-pick-' + item.id"
                [checked]="item.checked"
                [disabled]="item.inherited || locked()"
                (checkedChange)="checkedChange.emit({ id: item.id, checked: $event })"
              />
              <span class="min-w-0 wrap-anywhere">
                <bdi>{{ item.title }}</bdi>
                @if (item.inherited) {
                  <span class="block text-xs text-muted-foreground">{{ copy.inherited }}</span>
                }
              </span>
            </label>
          </div>
          @if (item.expanded) {
            @if (item.children.length > 0) {
              <app-report-picker-list
                [items]="item.children"
                [depth]="depth() + 1"
                [locked]="locked()"
                (checkedChange)="checkedChange.emit($event)"
                (expandedChange)="expandedChange.emit($event)"
                (more)="more.emit($event)"
                (retry)="retry.emit($event)"
              />
            }
            @if (item.loading) {
              <p class="m-0 ps-(--eg-space-8) text-sm text-muted-foreground">{{ copy.loading }}</p>
            }
            @if (item.failed) {
              <div class="flex flex-wrap items-center gap-(--eg-space-3) ps-(--eg-space-8)">
                <p class="m-0 text-sm text-destructive" role="alert">{{ copy.loadFailed }}</p>
                <button
                  hlmBtn
                  type="button"
                  [variant]="'outline'"
                  [attr.data-retry]="item.id"
                  (click)="retry.emit(item.id)"
                >
                  {{ copy.retry }}
                </button>
              </div>
            } @else if (item.more && !item.loading) {
              <button
                hlmBtn
                type="button"
                [variant]="'outline'"
                class="ms-(--eg-space-8) mt-(--eg-space-1)"
                [attr.data-more]="item.id"
                (click)="more.emit(item.id)"
              >
                {{ copy.loadMore }}
              </button>
            }
            @if (item.capped) {
              <p class="m-0 ps-(--eg-space-8) text-sm text-muted-foreground" role="note">
                {{ copy.cappedNodes }}
              </p>
            }
          }
        </li>
      }
    </ul>
  `,
})
export class ReportPickerListComponent {
  readonly items = input.required<readonly PickerItem[]>();
  readonly depth = input(0);
  /** A tick the owner would ignore must not change the box. */
  readonly locked = input(false);
  readonly checkedChange = output<PickerCheck>();
  readonly expandedChange = output<string>();
  readonly more = output<string>();
  readonly retry = output<string>();

  protected readonly copy = REPORT_PICKER_COPY;
  protected readonly expand = expandLabel;
  protected readonly collapse = collapseLabel;
}
