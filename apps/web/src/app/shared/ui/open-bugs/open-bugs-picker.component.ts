import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  input,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import type { TrackerBugDto } from '@evidgate/sdk';
import { isApiRequestError } from '../../../core/http/api-error';
import type { OpenBugs } from '../../tracker-bugs/open-bugs.store';
import { StatusPillComponent } from '../chips/status-pill.component';
import { ErrorPatternComponent } from '../states/error-pattern.component';
import { InlineFeedbackComponent } from '../states/inline-feedback.component';
import { LoadingPatternComponent } from '../states/loading-pattern.component';
import { escapeFormatChars } from '../values/ref-name-display';
import { bugStateOf } from './bug-state';
import { bugLabel, BUG_REFUSALS, OPEN_BUGS_COPY, resultCount } from './open-bugs.copy';

let nextPicker = 0;

/** Past this many rows the list asks for a narrower search instead of growing. */
const ROW_LIMIT = 200;

/** Inline bug search: closed and unknown-status bugs are listed with that status shown. */
@Component({
  selector: 'app-open-bugs-picker',
  imports: [
    HlmButton,
    HlmInput,
    HlmLabel,
    ErrorPatternComponent,
    InlineFeedbackComponent,
    LoadingPatternComponent,
    StatusPillComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  // Escape is taken on the host so it never reaches a dialog around the picker.
  host: { class: 'block min-w-0', '(keydown.escape)': 'escape($event)' },
  template: `
    <section
      class="flex min-w-0 flex-col gap-(--eg-space-3) rounded-(--eg-radius-md) border border-border p-(--eg-space-3)"
      data-bug-picker
      [attr.aria-labelledby]="titleId"
    >
      <h4 class="m-0 text-sm font-semibold" [id]="titleId" [attr.aria-level]="headingLevel()">
        {{ copy.pickerTitle }}
      </h4>
      <div class="flex min-w-0 flex-col gap-(--eg-space-1)">
        <label hlmLabel [for]="searchId">{{ copy.search }}</label>
        <input
          #search
          hlmInput
          type="search"
          autocomplete="off"
          class="min-w-0 pointer-coarse:min-h-(--eg-control-touch)"
          [id]="searchId"
          [value]="picker().term"
          (input)="type($event)"
        />
      </div>
      <p role="status" class="sr-only">{{ announcement() }}</p>
      @if (refusal(); as message) {
        <app-inline-feedback
          data-bug-refusal
          [tone]="'destructive'"
          [title]="copy.failed"
          [description]="message"
        />
      }
      @switch (picker().status) {
        @case ('loading') {
          <app-loading-pattern [busy]="true" [label]="copy.pickerLoading" />
        }
        @case ('error') {
          <app-error-pattern
            [bare]="true"
            [headingLevel]="headingLevel()"
            [error]="failure()"
            (retry)="bugs().reloadCandidates()"
          />
        }
        @default {
          @if (rows().length === 0) {
            <p class="m-0 text-sm text-muted-foreground" data-picker-empty>
              {{ picker().term.trim() ? copy.pickerEmpty : copy.pickerNone }}
            </p>
          } @else {
            <ul class="m-0 max-h-80 list-none divide-y divide-border overflow-y-auto p-0">
              @for (row of rows(); track row.bug.tracker_item_id) {
                <li
                  class="flex min-w-0 flex-wrap items-center justify-between gap-(--eg-space-2) py-(--eg-space-2)"
                  [attr.data-candidate]="row.bug.key"
                >
                  <span
                    class="flex min-w-0 flex-1 flex-wrap items-center gap-(--eg-space-2) wrap-anywhere"
                  >
                    <span class="font-mono text-sm">{{ row.key }}</span>
                    @if (row.title !== null) {
                      <bdi class="min-w-0">{{ row.title }}</bdi>
                    }
                    <app-status-pill [tone]="row.state.tone" [label]="row.state.label" />
                  </span>
                  @if (row.linked) {
                    <span class="text-sm text-muted-foreground">{{ copy.alreadyLinked }}</span>
                  } @else {
                    <button
                      hlmBtn
                      type="button"
                      data-choose
                      class="pointer-coarse:min-h-(--eg-control-touch)"
                      [variant]="'outline'"
                      [size]="'sm'"
                      [attr.aria-label]="row.name"
                      [attr.aria-disabled]="linking() !== null"
                      [attr.aria-busy]="linking() === row.bug.tracker_item_id"
                      (click)="choose.emit(row.bug)"
                    >
                      {{ linking() === row.bug.tracker_item_id ? copy.linking : copy.choose }}
                    </button>
                  }
                </li>
              }
            </ul>
          }
          @if (picker().more === 'error') {
            <app-inline-feedback [tone]="'destructive'" [title]="copy.moreFailed" />
          }
          @if (picker().cursor !== null) {
            @if (rows().length < limit) {
              <button
                hlmBtn
                type="button"
                data-load-more
                class="self-start pointer-coarse:min-h-(--eg-control-touch)"
                [variant]="'outline'"
                [size]="'sm'"
                [attr.aria-busy]="picker().more === 'loading'"
                [attr.aria-disabled]="picker().more === 'loading'"
                (click)="more()"
              >
                {{ copy.loadMore }}
              </button>
            } @else {
              <p class="m-0 text-sm text-muted-foreground" data-picker-limit>
                {{ copy.pickerLimit }}
              </p>
            }
          }
        }
      }
      <button
        hlmBtn
        type="button"
        data-picker-close
        class="self-end pointer-coarse:min-h-(--eg-control-touch)"
        [variant]="'ghost'"
        [size]="'sm'"
        (click)="closed.emit()"
      >
        {{ copy.close }}
      </button>
    </section>
  `,
})
export class OpenBugsPickerComponent {
  private readonly injector = inject(Injector);
  readonly bugs = input.required<OpenBugs>();
  readonly headingLevel = input<3 | 4>(4);
  readonly choose = output<TrackerBugDto>();
  readonly closed = output<void>();

  private readonly search = viewChild.required<ElementRef<HTMLInputElement>>('search');
  private readonly uid = nextPicker++;
  protected readonly titleId = `bug-picker-title-${this.uid}`;
  protected readonly searchId = `bug-picker-search-${this.uid}`;
  protected readonly copy = OPEN_BUGS_COPY;
  protected readonly limit = ROW_LIMIT;

  protected readonly picker = computed(() => this.bugs().ui().picker);
  protected readonly linking = computed(() => this.bugs().ui().linkingId);
  protected readonly refusal = computed(() => {
    const refusal = this.bugs().ui().refusal;
    return refusal ? BUG_REFUSALS[refusal] : null;
  });
  protected readonly failure = computed(() => {
    const error = this.picker().error;
    return isApiRequestError(error) ? error.error : null;
  });
  protected readonly rows = computed(() => {
    const linked = this.bugs().linkedIds();
    return this.picker().rows.map((bug) => ({
      bug,
      key: escapeFormatChars(bug.key),
      title: bug.title === null || bug.title === undefined ? null : escapeFormatChars(bug.title),
      state: bugStateOf(bug),
      linked: linked.has(bug.tracker_item_id),
      name: bugLabel(bug.key, 'link'),
    }));
  });
  protected readonly announcement = computed(() =>
    this.picker().status === 'ready' ? resultCount(this.rows().length) : '',
  );

  constructor() {
    afterNextRender(() => this.search().nativeElement.focus());
  }

  protected type(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.bugs().searchFor(event.target.value);
  }

  /** The button leaves with the last page or at the row limit, so focus moves back to the search field. */
  protected async more(): Promise<void> {
    await this.bugs().loadMore();
    if (this.picker().cursor === null || this.rows().length >= ROW_LIMIT) {
      afterNextRender(() => this.search().nativeElement.focus(), { injector: this.injector });
    }
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.closed.emit();
  }
}
