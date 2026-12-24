// One group's card in whatever state its own read is in, so one failed read leaves the others usable.

import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';

import { CurrentValueFormComponent } from '../settings/current-value-form.component';
import { LoadFailureComponent } from '../settings/load-failure.component';
import type { SettingsStore } from '../settings/settings.store';

@Component({
  selector: 'ops-group-card',
  imports: [CurrentValueFormComponent, LoadFailureComponent, LoadingPatternComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @switch (store().screen().status) {
      @case ('loading') {
        <app-loading-pattern [layout]="'form'" [busy]="true" />
      }
      @case ('failed') {
        @if (error(); as error) {
          <ops-load-failure
            [error]="error"
            [context]="store().group.context"
            (retry)="store().load()"
            (back)="back.emit()"
          />
        }
      }
      @case ('ready') {
        <ops-current-value-form [store]="store()" [headingLevel]="3" />
      }
    }
  `,
})
export class GroupCardComponent {
  readonly store = input.required<SettingsStore>();
  /** The operator leaves a screen this account may not open. */
  readonly back = output<void>();
  protected readonly error = computed(() => {
    const screen = this.store().screen();
    return screen.status === 'failed' ? screen.error : null;
  });
}
