import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  input,
  output,
  viewChildren,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import { RUN_CASE_COPY, RUN_RESULT_COPY } from './manual-run.copy';
import { KEY_LABELS } from './manual-run-shortcuts';
import type { ResultStatus } from './manual-run.model';

const RESULTS: readonly { readonly status: ResultStatus; readonly key: string }[] = [
  { status: 'passed', key: KEY_LABELS.passed },
  { status: 'failed', key: KEY_LABELS.failed },
  { status: 'blocked', key: KEY_LABELS.blocked },
  { status: 'skipped', key: KEY_LABELS.skipped },
];

/**
 * The four result buttons and case navigation. A blocked press is still emitted so the page can
 * say why; a run nobody may write renders no result button at all.
 */
@Component({
  selector: 'app-manual-run-result-bar',
  imports: [HlmButton],
  template: `
    @if (writable()) {
      <div
        role="group"
        data-result-buttons
        class="grid grid-cols-2 gap-(--eg-space-2) md:flex md:flex-wrap"
        [attr.aria-label]="copy.barLabel"
      >
        @for (result of results; track result.status) {
          <button
            #resultButton
            hlmBtn
            type="button"
            [variant]="'outline'"
            class="min-h-(--eg-control-touch) justify-center gap-(--eg-space-2) whitespace-normal aria-disabled:opacity-50"
            [attr.data-result]="result.status"
            [attr.aria-disabled]="!canRecord()"
            [attr.aria-describedby]="blockedReason() ? 'manual-run-blocked' : null"
            [attr.aria-keyshortcuts]="showKeys() ? result.key : null"
            (click)="record.emit(result.status)"
          >
            {{ labels[result.status] }}
            @if (showKeys()) {
              <kbd
                aria-hidden="true"
                class="rounded-(--eg-radius-sm) border border-border px-(--eg-space-1) font-mono text-xs"
                >{{ result.key }}</kbd
              >
            }
          </button>
        }
      </div>
      @if (blockedReason(); as reason) {
        <p id="manual-run-blocked" class="m-0 text-sm text-muted-foreground" data-blocked-reason>
          {{ reason }}
        </p>
      }
    }
    <div
      role="group"
      data-case-navigation
      class="flex flex-wrap gap-(--eg-space-2)"
      [attr.aria-label]="copy.navLabel"
    >
      <button
        hlmBtn
        type="button"
        data-previous
        [variant]="'ghost'"
        class="min-h-(--eg-control-touch) gap-(--eg-space-2) aria-disabled:opacity-50"
        [attr.aria-disabled]="!hasPrevious()"
        [attr.aria-keyshortcuts]="showKeys() ? keys.previous : null"
        (click)="hasPrevious() && previous.emit()"
      >
        {{ caseCopy.previous }}
        @if (showKeys()) {
          <kbd
            aria-hidden="true"
            class="rounded-(--eg-radius-sm) border border-border px-(--eg-space-1) font-mono text-xs"
            >{{ keys.previous }}</kbd
          >
        }
      </button>
      <button
        hlmBtn
        type="button"
        data-next
        [variant]="'ghost'"
        class="min-h-(--eg-control-touch) gap-(--eg-space-2) aria-disabled:opacity-50"
        [attr.aria-disabled]="!hasNext()"
        [attr.aria-keyshortcuts]="showKeys() ? keys.next : null"
        (click)="hasNext() && next.emit()"
      >
        {{ caseCopy.next }}
        @if (showKeys()) {
          <kbd
            aria-hidden="true"
            class="rounded-(--eg-radius-sm) border border-border px-(--eg-space-1) font-mono text-xs"
            >{{ keys.next }}</kbd
          >
        }
      </button>
      <button
        hlmBtn
        type="button"
        data-next-open
        [variant]="'ghost'"
        class="min-h-(--eg-control-touch) gap-(--eg-space-2) whitespace-normal"
        [attr.aria-keyshortcuts]="showKeys() ? keys.nextOpen : null"
        (click)="nextOpen.emit()"
      >
        {{ caseCopy.nextOpen }}
        @if (showKeys()) {
          <kbd
            aria-hidden="true"
            class="rounded-(--eg-radius-sm) border border-border px-(--eg-space-1) font-mono text-xs"
            >{{ keys.nextOpen }}</kbd
          >
        }
      </button>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
})
export class ManualRunResultBarComponent {
  /** False on a closed run or without the write right: no result control exists then. */
  readonly writable = input.required<boolean>();
  readonly canRecord = input.required<boolean>();
  readonly blockedReason = input<string | null>(null);
  readonly showKeys = input(true);
  readonly hasPrevious = input.required<boolean>();
  readonly hasNext = input.required<boolean>();
  readonly record = output<ResultStatus>();
  readonly previous = output<void>();
  readonly next = output<void>();
  readonly nextOpen = output<void>();

  protected readonly results = RESULTS;
  protected readonly keys = KEY_LABELS;
  protected readonly labels = MANUAL_RUN_STATUS_LABELS;
  protected readonly copy = RUN_RESULT_COPY;
  protected readonly caseCopy = RUN_CASE_COPY;
  private readonly buttons = viewChildren<ElementRef<HTMLButtonElement>>('resultButton');

  focusResult(status: ResultStatus): void {
    const index = RESULTS.findIndex((result) => result.status === status);
    this.buttons()[index]?.nativeElement.focus();
  }
}
