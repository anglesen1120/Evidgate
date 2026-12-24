import {
  afterNextRender,
  computed,
  EnvironmentInjector,
  inject,
  linkedSignal,
  signal,
  type Signal,
} from '@angular/core';

/** What a record View dialog shows: the record, or the words that it is no longer in the list. */
export type RecordViewState<T> =
  | { readonly kind: 'record'; readonly record: T }
  | { readonly kind: 'gone'; readonly record: null };

export interface RecordViewOptions<T> {
  /** Value of `data-view-record` on every row's View button of this list. */
  readonly kind: string;
  readonly rows: Signal<readonly T[]>;
  readonly idOf: (row: T) => string;
  /** True once `rows` is the server's answer for `scope`; false while it loads or failed. */
  readonly settled: Signal<boolean>;
  /** Organization/project the rows belong to; a selection never outlives it. */
  readonly scope: Signal<string | null>;
  /** The element that holds the list's View buttons. */
  readonly root: () => HTMLElement;
  /** Where focus goes when the row is gone: the list's heading. */
  readonly fallback: () => HTMLElement | null;
}

interface Selection {
  readonly id: string;
  readonly scope: string | null;
}

/** Copy of the shared "record is gone" state, in the source locale. */
export const RECORD_VIEW_COPY = {
  goneTitle: $localize`:@@settings.record.gone-title:Record no longer available`,
  gone: $localize`:@@settings.record.gone:This record is no longer in the list.`,
};

/** Creates a record view selection inside the calling component's injection context. */
export function recordView<T>(options: RecordViewOptions<T>): RecordView<T> {
  return new RecordView(options, inject(EnvironmentInjector));
}

/**
 * Selection of one record of a list by id, so the dialog survives the list reloading beneath it:
 * it keeps showing the record (the last one read while the list is not settled), says in words
 * that the record is gone once a settled list no longer holds it, and never shows a record of
 * another scope.
 */
export class RecordView<T> {
  private readonly options: RecordViewOptions<T>;
  private readonly environment: EnvironmentInjector;
  /** The list's own control that opened the record, when it had focus. */
  private opener: HTMLElement | null = null;
  private readonly selection = signal<Selection | null>(null);
  private readonly found = computed(() => {
    const selected = this.selection();
    return selected && selected.scope === this.options.scope()
      ? this.options.rows().find((row) => this.options.idOf(row) === selected.id)
      : undefined;
  });
  private readonly remembered = linkedSignal<
    { selected: Selection | null; found: T | undefined },
    T | null
  >({
    source: () => ({ selected: this.selection(), found: this.found() }),
    computation: (source, previous) =>
      source.found ??
      (previous !== undefined &&
      source.selected !== null &&
      previous.source.selected?.id === source.selected.id &&
      previous.source.selected.scope === source.selected.scope
        ? previous.value
        : null),
  });

  readonly state: Signal<RecordViewState<T> | null>;
  readonly isOpen = computed(() => this.selection() !== null);

  constructor(options: RecordViewOptions<T>, environment: EnvironmentInjector) {
    this.options = options;
    this.environment = environment;
    this.state = computed<RecordViewState<T> | null>(() => {
      const selected = this.selection();
      if (selected === null) return null;
      if (selected.scope !== options.scope()) return { kind: 'gone', record: null };
      const found = this.found();
      const kept = this.remembered();
      if (found !== undefined) return { kind: 'record', record: found };
      return !options.settled() && kept !== null
        ? { kind: 'record', record: kept }
        : { kind: 'gone', record: null };
    });
  }

  open(id: string): void {
    const active = document.activeElement;
    this.opener =
      active instanceof HTMLElement && this.options.root().contains(active) ? active : null;
    this.selection.set({ id, scope: this.options.scope() });
  }

  /** Close for a follow-up dialog, which takes focus and hands it back itself. */
  dismiss(): void {
    this.selection.set(null);
  }

  /** Close the dialog; focus returns to its opener, else the row's View button, else the heading. */
  close(): void {
    const selected = this.selection();
    if (selected === null) return;
    const { kind, root, fallback } = this.options;
    const host = root();
    const sameScope = selected.scope === this.options.scope();
    const opener = this.opener;
    this.selection.set(null);
    const restore = () => {
      const row = !sameScope
        ? null
        : opener?.isConnected
          ? opener
          : host.querySelector<HTMLElement>(
              `[data-view-record="${CSS.escape(kind)}"][data-record-id="${CSS.escape(selected.id)}"]`,
            );
      if (row?.isConnected && !row.matches(':disabled')) row.focus();
      else {
        const target = fallback();
        if (target) {
          if (!target.hasAttribute('tabindex')) target.tabIndex = -1;
          target.focus();
        }
      }
    };
    restore();
    // Runs again after the dialog's focus trap is gone, even when the list is torn down meanwhile.
    afterNextRender(restore, { injector: this.environment });
  }
}
