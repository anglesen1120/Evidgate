import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  untracked,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ReleaseOptionsStore } from './manual-run-release-options.store';

/** The select's value for "no release": an empty string would read as nothing chosen. */
const NONE = 'none';

const COPY = {
  none: $localize`:@@authoring.manual-runs.release-picker.none:No release`,
  choose: $localize`:@@authoring.manual-runs.release-picker.choose:Choose a release`,
  loading: $localize`:@@authoring.manual-runs.release-picker.loading:Loading releases`,
  empty: $localize`:@@authoring.manual-runs.release-picker.empty:This project has no active release. Only an active release can be attached to a run.`,
  onlyActive: $localize`:@@authoring.manual-runs.release-picker.only-active:Only active releases can be attached.`,
  oneDraft: $localize`:@@authoring.manual-runs.release-picker.one-draft:1 draft release is not offered until it is activated.`,
  more: $localize`:@@authoring.manual-runs.release-picker.more:Load more releases`,
};

function draftsText(count: number): string {
  return $localize`:@@authoring.manual-runs.release-picker.drafts:${count}:count: draft releases are not offered until they are activated.`;
}

/** Picks an active release of the project by name; the id is never typed or shown. */
@Component({
  selector: 'app-manual-run-release-picker',
  imports: [HlmButton, HlmLabel, HlmSelectImports, RequestStateComponent],
  providers: [ReleaseOptionsStore],
  template: `
    <label hlmLabel [for]="inputId()">{{ label() }}</label>
    <hlm-select
      [value]="selected()"
      [itemToString]="nameOf"
      [disabled]="readOnly()"
      (valueChange)="choose($event)"
    >
      <hlm-select-trigger
        class="h-auto min-h-(--eg-control-touch) w-full text-start whitespace-normal wrap-anywhere"
        [buttonId]="inputId()"
        [aria-describedby]="describedBy()"
        [aria-invalid]="!!error()"
        [forceInvalid]="!!error()"
      >
        <hlm-select-value />
        <hlm-select-placeholder>{{ copy.choose }}</hlm-select-placeholder>
      </hlm-select-trigger>
      <hlm-select-content
        *hlmSelectPortal
        class="overflow-y-hidden [&>[role=listbox]]:min-h-0 [&>[role=listbox]]:overflow-y-auto"
        [aria-label]="label()"
      >
        @if (allowNone()) {
          <hlm-select-item [value]="none">{{ copy.none }}</hlm-select-item>
        }
        @for (release of store.active(); track release.release_id) {
          <hlm-select-item [value]="release.release_id">
            <bdi class="wrap-anywhere">{{ nameOf(release.release_id) }}</bdi>
          </hlm-select-item>
        }
      </hlm-select-content>
    </hlm-select>
    @if (error(); as message) {
      <p class="m-0 text-sm text-destructive wrap-anywhere" [id]="inputId() + '-error'">
        {{ message }}
      </p>
    }
    @if (store.status() !== 'ready') {
      <app-request-state
        [status]="store.status()"
        [error]="store.error()"
        [loadingLabel]="copy.loading"
        [retryEligible]="store.retryReady()"
        (retry)="store.retry()"
      />
    } @else {
      <p
        class="m-0 text-sm text-muted-foreground wrap-anywhere"
        data-release-note
        [id]="inputId() + '-note'"
      >
        {{ note() }}
      </p>
      @if (store.error(); as failure) {
        <app-request-state
          [status]="'error'"
          [error]="failure"
          [retryEligible]="store.retryReady()"
          (retry)="store.retry()"
        />
      } @else if (store.nextCursor()) {
        <button
          hlmBtn
          type="button"
          data-more-releases
          [variant]="'outline'"
          class="min-h-(--eg-control-touch) w-fit max-sm:w-full aria-disabled:opacity-50"
          [attr.aria-busy]="store.loadingMore()"
          [attr.aria-disabled]="store.loadingMore()"
          (click)="loadMore()"
        >
          {{ store.loadingMore() ? copy.loading : copy.more }}
        </button>
      }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
})
export class ManualRunReleasePickerComponent {
  protected readonly store = inject(ReleaseOptionsStore);
  private readonly document = inject(DOCUMENT);

  readonly inputId = input.required<string>();
  readonly label = input.required<string>();
  readonly projectId = input.required<string>();
  /** The chosen release id; empty when none is chosen. */
  readonly value = input.required<string>();
  readonly allowNone = input(false);
  readonly readOnly = input(false);
  readonly error = input<string | null>(null);
  readonly picked = output<string>();

  protected readonly copy = COPY;
  protected readonly none = NONE;
  protected readonly selected = computed(() => this.value() || (this.allowNone() ? NONE : null));
  private readonly names = computed(
    () =>
      new Map(
        this.store
          .active()
          .map((release) => [release.release_id, escapeFormatChars(release.name)] as const),
      ),
  );
  protected readonly note = computed(() => {
    const drafts = this.store.drafts();
    const first =
      this.store.active().length === 0 && !this.store.nextCursor()
        ? this.copy.empty
        : this.copy.onlyActive;
    if (drafts === 0) return first;
    return `${first} ${drafts === 1 ? this.copy.oneDraft : draftsText(drafts)}`;
  });
  protected readonly describedBy = computed(() => {
    const ids = [
      this.error() ? `${this.inputId()}-error` : null,
      this.store.status() === 'ready' ? `${this.inputId()}-note` : null,
    ].filter(Boolean);
    return ids.length ? ids.join(' ') : null;
  });

  constructor() {
    effect(() => {
      const projectId = this.projectId();
      untracked(() => this.store.open(projectId));
    });
  }

  protected readonly nameOf = (value: unknown): string => {
    if (value === NONE) return this.copy.none;
    return typeof value === 'string' ? (this.names().get(value) ?? '') : '';
  };

  protected choose(value: unknown): void {
    if (typeof value !== 'string') return;
    this.picked.emit(value === NONE ? '' : value);
  }

  /** The button leaves with the last page: focus goes back to the list it filled. */
  protected async loadMore(): Promise<void> {
    await this.store.loadMore();
    if (!this.store.nextCursor()) this.document.getElementById(this.inputId())?.focus();
  }
}
