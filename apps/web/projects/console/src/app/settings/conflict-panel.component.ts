// The unsaved values beside the newer ones on the server. Nothing is sent from here: the operator
// picks whose values the form holds, or publishes the kept ones over the newer revision.

import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { BannerComponent } from '../ui/banner.component';
import { SECRET_DROPPED } from '../ui/secret-field.component';
import { inForce, shownValue } from './settings-group';
import type { SettingsStore } from './settings.store';

@Component({
  selector: 'ops-conflict-panel',
  imports: [BannerComponent, HlmButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <ops-banner [tone]="'warning'" [heading]="heading" [takesFocus]="true">
      <p class="m-0" i18n="@@console.conflict.body">
        Your change was not saved. The values below were read again from the server.
      </p>
      <p class="m-0 text-xs">
        <span i18n="@@console.conflict.revision">Revision on the server now</span>
        <code class="ms-(--eg-space-2) wrap-anywhere">{{ revision() }}</code>
      </p>
      <table class="w-full border-collapse bg-card text-foreground max-md:block">
        <caption class="sr-only" i18n="@@console.conflict.caption">
          Your unsaved values compared with the current values
        </caption>
        <thead class="max-md:sr-only">
          <tr>
            <th
              scope="col"
              class="border border-border p-(--eg-space-4) text-start"
              i18n="@@console.conflict.field"
            >
              Field
            </th>
            <th
              scope="col"
              class="border border-border p-(--eg-space-4) text-start"
              i18n="@@console.conflict.yours"
            >
              Yours (not saved)
            </th>
            <th
              scope="col"
              class="border border-border p-(--eg-space-4) text-start"
              i18n="@@console.conflict.current"
            >
              Current on the server
            </th>
          </tr>
        </thead>
        <tbody class="max-md:block">
          @for (row of rows(); track row.name) {
            <tr class="max-md:block">
              <th scope="row" class="border border-border p-(--eg-space-4) text-start max-md:block">
                {{ row.label }}
              </th>
              <td class="border border-border p-(--eg-space-4) wrap-anywhere max-md:block">
                <span class="font-semibold md:hidden" aria-hidden="true">{{ yoursLabel }}: </span
                >{{ row.yours }}
              </td>
              <td class="border border-border p-(--eg-space-4) wrap-anywhere max-md:block">
                <span class="font-semibold md:hidden" aria-hidden="true">{{ currentLabel }}: </span
                >{{ row.current }}
              </td>
            </tr>
          }
        </tbody>
      </table>
      @if (store().droppedSlots().length > 0) {
        <p class="m-0">{{ secretDropped }}</p>
      }
      <div class="flex flex-wrap gap-(--eg-space-3)">
        <button
          type="button"
          hlmBtn
          [variant]="'outline'"
          (click)="store().useCurrent()"
          i18n="@@console.conflict.use-current"
        >
          Use the current values
        </button>
        <button
          type="button"
          hlmBtn
          [variant]="'outline'"
          (click)="store().keepMine()"
          i18n="@@console.conflict.keep"
        >
          Keep my values and review
        </button>
      </div>
      <p class="m-0 text-xs" i18n="@@console.conflict.nothing-sent">
        Nothing is sent until you publish again.
      </p>
    </ops-banner>
  `,
})
export class ConflictPanelComponent {
  readonly store = input.required<SettingsStore>();
  protected readonly secretDropped = SECRET_DROPPED;
  protected readonly heading = $localize`:@@console.conflict.title:Someone else published a newer revision`;
  protected readonly yoursLabel = $localize`:@@console.conflict.yours:Yours (not saved)`;
  protected readonly currentLabel = $localize`:@@console.conflict.current:Current on the server`;
  protected readonly revision = computed(() =>
    escapeFormatChars(this.store().current()?.view.revision.id ?? ''),
  );
  protected readonly rows = computed(() => {
    const store = this.store();
    const draft = store.draft();
    const view = store.current()?.view;
    return store.group.fields.map((field) => ({
      name: field.name,
      label: field.rowLabel ?? field.label,
      yours: escapeFormatChars(draft[field.name] ?? ''),
      current: shownValue(field, inForce(view, field.name)),
    }));
  });
}
