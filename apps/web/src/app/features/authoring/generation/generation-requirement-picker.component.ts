// Picks saved requirements as checklist sources. The list has no server search, so the search
// matches only the pages read so far and says when more exist.
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  input,
  signal,
  untracked,
  viewChild,
  viewChildren,
} from '@angular/core';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { HlmAlert, HlmAlertDescription } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { foldForSearch } from '../../../shell/layout/palette-index';
import { retainKeysetRows, RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { advanceWindow, type KeysetWindow } from '../requirements/requirements-window';
import { GenerationFlowStore } from './generation-flow.store';
import { blockingText } from './generation-messages';
import { MAX_REQUIREMENTS } from './generation-models';

const PAGE_SIZE = 50;

@Component({
  selector: 'app-generation-requirement-picker',
  imports: [
    HlmAlert,
    HlmAlertDescription,
    HlmButton,
    HlmCheckbox,
    HlmInput,
    HlmLabel,
    RequestStateComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation-requirement-picker.component.html',
  host: { class: 'block min-w-0', '(keydown.escape)': 'close($event)' },
})
export class GenerationRequirementPickerComponent {
  protected readonly cap = inject(RETAINED_ROWS_CAP);
  private readonly injector = inject(Injector);
  protected readonly flow = inject(GenerationFlowStore);

  readonly editable = input.required<boolean>();

  protected readonly max = MAX_REQUIREMENTS;
  protected readonly open = signal(false);
  protected readonly term = signal('');
  private readonly window = signal<KeysetWindow<RequirementListItemDto> | null>(null);
  protected readonly busy = signal(false);
  protected readonly failure = signal<ApiError | null>(null);
  protected readonly wait = createRetryAfterWait();
  protected readonly linkWait = createRetryAfterWait();
  private abort = new AbortController();

  private readonly toggleButton = viewChild<ElementRef<HTMLButtonElement>>('toggleButton');
  private readonly removeButtons = viewChildren<ElementRef<HTMLButtonElement>>('removeButton');

  protected readonly status = computed<'loading' | 'ready' | 'error'>(() => {
    if (this.window() !== null) return 'ready';
    return this.failure() === null ? 'loading' : 'error';
  });
  private readonly loaded = computed(() => this.window()?.rows ?? []);
  protected readonly total = computed(() => this.loaded().length);
  protected readonly matches = computed(() => {
    const needle = foldForSearch(this.term().trim());
    if (needle === '') return this.loaded();
    return this.loaded().filter((row) => foldForSearch(row.title).includes(needle));
  });
  protected readonly hasMore = computed(() => (this.window()?.nextCursor ?? null) !== null);
  protected readonly capped = computed(() => this.window()?.capped === true);
  protected readonly picked = computed(
    () => new Set(this.flow.requirements().map((pick) => pick.id)),
  );
  protected readonly full = computed(() => this.flow.requirements().length >= MAX_REQUIREMENTS);
  /** The server's or the last re-read's refusal of the picked requirements, on their control. */
  protected readonly refusal = computed(() => {
    const blocking = this.flow.blocking();
    if (blocking === null) return null;
    const { kind, requirementIndex } = blocking;
    if (!kind.startsWith('requirement') && kind !== 'mixed_sources') return null;
    const pick =
      requirementIndex === undefined ? undefined : this.flow.requirements()[requirementIndex];
    return { sentence: blockingText(kind, this.flow.locale()), subject: pick?.title ?? null };
  });
  private readonly projectId = computed(() => this.flow.projectId());

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.abort.abort();
      this.wait.clear();
      this.linkWait.clear();
    });
    // Another project's requirements never stay listed.
    effect(() => {
      this.projectId();
      untracked(() => this.reset());
    });
    effect(() => {
      const failed = this.flow.linked();
      untracked(() => this.linkWait.start(failed?.error?.retryAfterSeconds ?? null));
    });
  }

  protected toggleList(): void {
    this.open.update((value) => !value);
    if (this.open() && this.window() === null) void this.load();
  }

  protected close(event: Event): void {
    if (!this.open()) return;
    event.preventDefault();
    this.open.set(false);
    this.toggleButton()?.nativeElement.focus();
  }

  protected search(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.term.set(event.target.value);
  }

  /** Reads the first page, or the page after the rows already shown. */
  protected async load(): Promise<void> {
    const projectId = this.flow.projectId();
    if (projectId === null || this.busy() || !this.wait.ready()) return;
    const shown = this.window();
    const cursor = shown?.nextCursor ?? null;
    if (shown !== null && cursor === null) return;
    const signalled = this.abort.signal;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const query = { limit: PAGE_SIZE, ...(cursor === null ? {} : { cursor }) };
      // Resolved on first use: a run from text or a file never reads a requirement.
      const data = this.injector.get(RequirementsDataService);
      const page = await data.listRequirements(projectId, query, signalled);
      if (signalled.aborted) return;
      if (shown === null || cursor === null) {
        this.window.set(retainKeysetRows(page.items, page.next_cursor, this.cap));
      } else {
        const step = advanceWindow(shown, cursor, page, (row) => row.requirement_id, this.cap);
        if (step.outcome === 'refused') this.failure.set(step.error);
        else this.window.set(step.window);
      }
    } catch (error) {
      if (signalled.aborted) return;
      if (!isApiRequestError(error)) throw error;
      this.failure.set(error.error);
      this.wait.start(error.error.retryAfterSeconds);
    }
    this.busy.set(false);
  }

  protected toggle(row: RequirementListItemDto): void {
    if (this.picked().has(row.requirement_id)) {
      this.flow.removeRequirement(row.requirement_id);
      return;
    }
    this.flow.pickRequirement({
      id: row.requirement_id,
      title: row.title,
      versionNo: row.head_version_no,
      featureNodeId: row.feature_node_id,
    });
  }

  /** Focus stays in the list: the next remove button, else the one before, else the toggle. */
  protected remove(id: string, index: number): void {
    this.flow.removeRequirement(id);
    afterNextRender(
      () => {
        const buttons = this.removeButtons();
        const next = buttons[index] ?? buttons[index - 1] ?? this.toggleButton();
        next?.nativeElement.focus();
      },
      { injector: this.injector },
    );
  }

  protected removeLabel(title: string): string {
    return $localize`:@@authoring.generation.requirement-remove-label:Remove ${title}:title:`;
  }

  private reset(): void {
    this.abort.abort();
    this.abort = new AbortController();
    this.wait.clear();
    this.open.set(false);
    this.term.set('');
    this.window.set(null);
    this.failure.set(null);
    this.busy.set(false);
  }
}
