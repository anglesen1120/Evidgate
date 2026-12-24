import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  input,
  model,
  type OnInit,
  signal,
  viewChild,
} from '@angular/core';
import type { CaseDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { loadedCases, MAPPING_COPY } from './case-mapping.copy';
import { CasePickerStore } from './case-picker.store';

@Component({
  selector: 'app-case-picker',
  imports: [HlmButton, HlmInput, HlmLabel, StatusPillComponent, InlineFeedbackComponent],
  providers: [CasePickerStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)', 'data-testid': 'case-picker' },
  template: `
    <div class="grid min-w-0 gap-(--eg-space-2)">
      <label hlmLabel for="mapping-case-filter">{{ copy.filterCases }}</label>
      <input
        #filter
        hlmInput
        type="search"
        id="mapping-case-filter"
        class="min-h-(--eg-control-touch) w-full min-w-0"
        data-testid="case-picker-filter"
        [attr.aria-describedby]="'mapping-case-filter-hint'"
        [value]="query()"
        [disabled]="disabled()"
        (input)="query.set(filter.value)"
      />
      <p id="mapping-case-filter-hint" class="eg-type-caption text-muted-foreground">
        {{ copy.filterHint }}
      </p>
    </div>
    <p role="status" class="eg-type-caption" data-testid="case-picker-count">
      {{ store.loading() ? copy.loadingCases : store.cases().length ? countText() : '' }}
    </p>
    @if (store.suggestedMissing()) {
      <p class="text-(--eg-text-muted)" data-testid="case-picker-suggested-missing">
        {{ copy.suggestedMissing }}
      </p>
    }
    @if (options().length > 0) {
      <fieldset class="m-0 min-w-0 border-0 p-0" [disabled]="disabled()">
        <legend class="sr-only">{{ copy.cases }}</legend>
        <ul class="m-0 grid max-h-64 list-none gap-(--eg-space-2) overflow-y-auto p-0">
          @for (row of options(); track row.id) {
            <li class="min-w-0">
              <label
                class="flex min-h-(--eg-control-touch) min-w-0 cursor-pointer items-start gap-(--eg-space-3) rounded-(--eg-radius-md) border border-(--eg-border-control) p-(--eg-space-3) has-checked:border-primary has-checked:bg-(--eg-accent-soft)"
                data-testid="case-picker-option"
              >
                <input
                  type="radio"
                  name="mapping-case"
                  class="mt-(--eg-space-1) shrink-0 accent-(--eg-accent) focus-visible:outline-solid focus-visible:outline-(length:--eg-focus-width) focus-visible:outline-ring focus-visible:outline-offset-(--eg-focus-offset)"
                  [value]="row.id"
                  [checked]="selected()?.id === row.id"
                  (change)="selected.set(row)"
                />
                <span class="grid min-w-0 gap-(--eg-space-1) wrap-anywhere">
                  <bdi class="font-semibold">{{ display(row.name) }}</bdi>
                  <span class="text-xs text-(--eg-text-muted)"
                    ><bdi>{{ row.annotation_id }}</bdi>
                    @if (row.file_path) {
                      · <bdi>{{ display(row.file_path) }}</bdi>
                    }
                  </span>
                  @if (row.id === proposedId()) {
                    <app-status-pill
                      class="justify-self-start"
                      [tone]="'info'"
                      [label]="copy.suggestedTag"
                    />
                  }
                </span>
              </label>
            </li>
          }
        </ul>
      </fieldset>
    } @else if (!store.loading() && !store.error()) {
      <p data-testid="case-picker-empty">{{ emptyText() }}</p>
    }
    @if (store.error(); as failure) {
      <app-inline-feedback
        [tone]="'destructive'"
        data-testid="case-picker-error"
        [title]="copy.casesFailed"
        [description]="failure.requestId ? copy.requestId + ': ' + failure.requestId : undefined"
        [actionLabel]="failure.kind === 'forbidden' ? undefined : copy.retry"
        (action)="retry()"
      />
    } @else if (store.nextCursor()) {
      <button
        hlmBtn
        type="button"
        [variant]="'outline'"
        class="justify-self-start aria-disabled:opacity-60"
        data-testid="case-picker-more"
        [attr.aria-disabled]="store.loadingMore()"
        [attr.aria-busy]="store.loadingMore()"
        (click)="loadMore($event.currentTarget)"
      >
        {{ store.loadingMore() ? copy.loadingMore : copy.loadMore }}
      </button>
    }
  `,
})
export class CasePickerComponent implements OnInit {
  protected readonly store = inject(CasePickerStore);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  protected readonly copy = MAPPING_COPY;
  protected readonly display = escapeFormatChars;
  private readonly filterBox = viewChild.required<ElementRef<HTMLInputElement>>('filter');
  readonly projectId = input.required<string>();
  /** The server's proposal: preselected only, never sent without a press. */
  readonly proposedId = input<string | null>(null);
  readonly disabled = input(false);
  readonly selected = model<CaseDto | null>(null);
  protected readonly query = signal('');
  protected readonly options = computed(() => {
    const suggested = this.store.suggested();
    const all = suggested
      ? [suggested, ...this.store.cases().filter((row) => row.id !== suggested.id)]
      : this.store.cases();
    const needle = this.query().trim().toLocaleLowerCase();
    if (needle === '') return all;
    return all.filter((row) =>
      [row.name, row.annotation_id, row.file_path ?? ''].some((text) =>
        text.toLocaleLowerCase().includes(needle),
      ),
    );
  });
  protected readonly countText = computed(() =>
    loadedCases(this.store.cases().length, this.store.nextCursor() !== null),
  );
  protected readonly emptyText = computed(() => {
    if (this.store.nextCursor() !== null) return this.copy.noMatchPartial;
    return this.store.cases().length === 0 ? this.copy.noCases : this.copy.noMatch;
  });

  ngOnInit(): void {
    this.load();
  }

  protected retry(): void {
    // The error block leaves as the read starts, and its button takes focus with it.
    this.filterBox().nativeElement.focus();
    void this.store.loadMore();
  }

  protected async loadMore(button: EventTarget | null): Promise<void> {
    if (this.store.loadingMore()) return;
    const before = this.store.cases().length;
    await this.store.loadMore();
    if (this.store.abort.signal.aborted) return;
    const leaving = this.store.nextCursor() === null || this.store.error() !== null;
    // Asked before the render removes the button: the dialog moves lost focus to its title.
    if (!leaving || button !== this.host.nativeElement.ownerDocument.activeElement) return;
    afterNextRender(() => this.focusAdded(before), { injector: this.injector });
  }

  private focusAdded(before: number): void {
    const added = this.store.cases()[before]?.id;
    const radios = this.host.nativeElement.querySelectorAll<HTMLInputElement>(
      'input[name="mapping-case"]',
    );
    const first = Array.from(radios).find((radio) => radio.value === added);
    (first ?? this.filterBox().nativeElement).focus();
  }

  /** After the server said the chosen case is gone, the loaded cases are stale too. */
  reload(): void {
    this.selected.set(null);
    this.load();
  }

  private load(): void {
    this.store.start(this.projectId());
    const proposed = this.proposedId();
    if (proposed === null || this.disabled()) return;
    void this.store.suggest(proposed).then((row) => {
      if (row && this.selected() === null) this.selected.set(row);
    });
  }
}
