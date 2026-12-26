import { ChangeDetectionStrategy, Component, input } from '@angular/core';

import { NumberValueComponent } from '../values/number-value.component';
import { creditDecimal } from './credit-amount';

/** One fact of a credit position: an amount, or the text shown when there is none. */
export interface CreditSummaryItem {
  readonly id: string;
  readonly label: string;
  readonly micro: number | null;
  readonly text: string;
}

/** Render-only definition list of credit facts; labels and fallback texts come from the caller. */
@Component({
  selector: 'app-credit-summary',
  imports: [NumberValueComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <dl
      class="m-0 grid min-w-0 grid-cols-1 gap-(--eg-space-4) sm:grid-cols-2 lg:grid-cols-3 wrap-anywhere"
    >
      @for (item of items(); track item.id) {
        <div
          class="grid min-w-0 content-start gap-(--eg-space-1)"
          [attr.data-credit-fact]="item.id"
        >
          <dt class="text-sm text-muted-foreground">{{ item.label }}</dt>
          <dd class="m-0 text-xl font-semibold">
            @if (item.micro !== null) {
              <app-number-value [value]="decimal(item.micro)" />
            } @else {
              <span class="text-sm font-normal text-muted-foreground">{{ item.text }}</span>
            }
          </dd>
        </div>
      }
    </dl>
  `,
})
export class CreditSummaryComponent {
  readonly items = input.required<readonly CreditSummaryItem[]>();
  protected readonly decimal = creditDecimal;
}
