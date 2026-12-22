import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { Router } from '@angular/router';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { REQUIREMENT_KIND_LABELS } from './requirements.copy';
import { REQUIREMENTS_EDITOR_COPY } from './requirements-editor.copy';
import type { RequirementTreeRow } from './requirements-hierarchy';
import { REQUIREMENTS_LIST_COPY } from './requirements-list.copy';
import { RequirementsRoute } from './requirements-route';
import { REQUIREMENTS_TREE_COPY } from './requirements-tree.copy';
import { RequirementsStore } from './requirements.store';

const TYPEAHEAD_RESET_MS = 800;
/** Most rows ever mounted at once; the flat list is the way to browse past this. */
const TREE_ROW_LIMIT = 200;
/** Deeper rows keep their level for assistive tech but stop indenting, so titles stay readable. */
const MAX_INDENT_LEVELS = 5;

interface TreeItem {
  readonly entry: RequirementTreeRow;
  /** First row under a parent that is not in the loaded window; drawn under the outside-group label. */
  readonly groupStart: boolean;
  /** Inline-start padding in rem. */
  readonly indent: number;
}

@Component({
  selector: 'app-requirements-tree',
  imports: [HlmButton, HlmIcon, InlineFeedbackComponent, RequestStateComponent],
  templateUrl: './requirements-tree.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class RequirementsTreeComponent {
  protected readonly requirements = inject(RequirementsStore);
  protected readonly route = inject(RequirementsRoute);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly selectedId = input<string | null>(null);
  protected readonly copy = REQUIREMENTS_EDITOR_COPY;
  protected readonly stateCopy = REQUIREMENTS_LIST_COPY;
  protected readonly kindLabels = REQUIREMENT_KIND_LABELS;
  protected readonly focusedId = signal<string | null>(null);
  private typeahead = '';
  private typeaheadAt = 0;
  private revealedFor: string | null = null;
  private readonly revealed = new Set<string>();

  protected readonly state = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.requirements.status();
    return status === 'idle' ? 'loading' : status;
  });

  /** A fixed block of visible rows that holds the selection, so clicking inside it never shifts it. */
  private readonly slice = computed(() => {
    const all = this.requirements.treeRows();
    const total = all.length;
    if (total <= TREE_ROW_LIMIT) return { rows: all, start: 0, total };
    const selected = this.selectedId();
    const index = all.findIndex((entry) => entry.row.requirement_id === selected);
    const block = Math.floor(Math.max(index, 0) / TREE_ROW_LIMIT) * TREE_ROW_LIMIT;
    const start = Math.min(block, total - TREE_ROW_LIMIT);
    return { rows: all.slice(start, start + TREE_ROW_LIMIT), start, total };
  });

  protected readonly windowNotice = computed(() => {
    const { rows, start, total } = this.slice();
    if (rows.length === total) return null;
    return REQUIREMENTS_TREE_COPY.windowed(start + 1, start + rows.length, total);
  });

  protected readonly items = computed<readonly TreeItem[]>(() =>
    this.slice().rows.map((entry, index, all) => ({
      entry,
      groupStart: !entry.parentLoaded && (all[index - 1]?.parentLoaded ?? true),
      indent: 0.5 + Math.min(entry.depth, MAX_INDENT_LEVELS) * 1.25,
    })),
  );

  /** Roving tab stop: the focused row, else the selected row, else the first row. */
  protected readonly tabStopId = computed<string | null>(() => {
    const rows = this.slice().rows;
    const ids = new Set(rows.map((entry) => entry.row.requirement_id));
    const focused = this.focusedId();
    if (focused !== null && ids.has(focused)) return focused;
    const selected = this.selectedId();
    if (selected !== null && ids.has(selected)) return selected;
    return rows[0]?.row.requirement_id ?? null;
  });

  constructor() {
    // A deep link or a just-created child must be on screen. Each ancestor is opened once per
    // selection, so a later collapse by the user stays collapsed while more rows arrive.
    effect(() => {
      const selected = this.selectedId();
      const ancestors = loadedAncestors(this.requirements.rows(), selected);
      if (selected !== this.revealedFor) {
        this.revealedFor = selected;
        this.revealed.clear();
      }
      untracked(() => {
        for (const id of ancestors) {
          if (this.revealed.has(id)) continue;
          this.revealed.add(id);
          if (!this.isExpanded(id)) this.requirements.toggleExpanded(id);
        }
      });
    });
  }

  protected isExpanded(id: string): boolean {
    return this.requirements.expanded().includes(id);
  }

  /** The warning leaves while the reload runs, so focus moves to the tree's tab stop first. */
  protected reload(): void {
    this.requirements.reload();
    const stop = this.tabStopId();
    if (stop !== null) this.focus(stop);
  }

  protected open(id: string): void {
    const commands = this.route.commands('requirements', id);
    if (commands) void this.router.navigate(commands);
  }

  /** The chevron is a pointer shortcut inside the row; keyboard users have the arrow keys. */
  protected activate(event: Event, id: string): void {
    if (event.target instanceof Element && event.target.closest('[data-disclosure]')) {
      this.requirements.toggleExpanded(id);
      return;
    }
    this.open(id);
  }

  protected keydown(event: KeyboardEvent, entry: RequirementTreeRow): void {
    if (event.isComposing || event.ctrlKey || event.metaKey || event.altKey) return;
    const rows = this.slice().rows;
    const index = rows.findIndex((row) => row.row.requirement_id === entry.row.requirement_id);
    if (index < 0) return;
    switch (event.key) {
      case 'ArrowDown':
        this.moveTo(event, rows[index + 1]);
        return;
      case 'ArrowUp':
        this.moveTo(event, rows[index - 1]);
        return;
      case 'Home':
        this.moveTo(event, rows[0]);
        return;
      case 'End':
        this.moveTo(event, rows.at(-1));
        return;
      case 'ArrowRight':
        this.expandOrEnter(event, entry, rows[index + 1]);
        return;
      case 'ArrowLeft':
        this.collapseOrParent(event, entry, rows, index);
        return;
      case 'Enter':
      case ' ':
        event.preventDefault();
        this.open(entry.row.requirement_id);
        return;
      default:
        if ([...event.key].length === 1) this.typeaheadFocus(event.key, rows, index);
    }
  }

  private moveTo(event: KeyboardEvent, target: RequirementTreeRow | undefined): void {
    if (!target) return;
    event.preventDefault();
    this.focus(target.row.requirement_id);
  }

  private expandOrEnter(
    event: KeyboardEvent,
    entry: RequirementTreeRow,
    next: RequirementTreeRow | undefined,
  ): void {
    if (!entry.hasChildren) return;
    event.preventDefault();
    const id = entry.row.requirement_id;
    if (!this.isExpanded(id)) {
      this.requirements.toggleExpanded(id);
      return;
    }
    if (next && next.depth === entry.depth + 1) this.focus(next.row.requirement_id);
  }

  private collapseOrParent(
    event: KeyboardEvent,
    entry: RequirementTreeRow,
    rows: readonly RequirementTreeRow[],
    index: number,
  ): void {
    const id = entry.row.requirement_id;
    if (entry.hasChildren && this.isExpanded(id)) {
      event.preventDefault();
      this.requirements.toggleExpanded(id);
      return;
    }
    if (entry.depth === 0) return;
    event.preventDefault();
    const parent = nearestShallower(rows, index, entry.depth);
    if (parent) this.focus(parent.row.requirement_id);
  }

  private typeaheadFocus(key: string, rows: readonly RequirementTreeRow[], index: number): void {
    const now = Date.now();
    if (now - this.typeaheadAt > TYPEAHEAD_RESET_MS) this.typeahead = '';
    this.typeaheadAt = now;
    this.typeahead = (this.typeahead + key).normalize('NFC');
    const needle = this.typeahead.toLocaleLowerCase();
    const count = rows.length;
    for (let step = 1; step <= count; step += 1) {
      const candidate = rows[(index + step) % count];
      if (candidate === undefined) continue;
      if (candidate.row.title.normalize('NFC').toLocaleLowerCase().startsWith(needle)) {
        this.focus(candidate.row.requirement_id);
        return;
      }
    }
  }

  private focus(id: string): void {
    this.focusedId.set(id);
    const element = this.host.nativeElement.querySelector<HTMLElement>(
      `[data-requirement-id="${CSS.escape(id)}"]`,
    );
    element?.focus();
  }
}

/** Ids of the loaded ancestors of a row, nearest first. */
function loadedAncestors(
  rows: readonly RequirementListItemDto[],
  id: string | null,
): readonly string[] {
  if (id === null) return [];
  const parents = new Map(rows.map((row) => [row.requirement_id, row.parent_requirement_id]));
  const chain = new Set<string>();
  let parent = parents.get(id);
  while (parent && parent !== id && parents.has(parent) && !chain.has(parent)) {
    chain.add(parent);
    parent = parents.get(parent);
  }
  return [...chain];
}

/** Nearest row above `index` with a smaller depth: the parent in a flattened tree. */
function nearestShallower(
  rows: readonly RequirementTreeRow[],
  index: number,
  depth: number,
): RequirementTreeRow | undefined {
  for (let i = index - 1; i >= 0; i -= 1) {
    const candidate = rows[i];
    if (candidate !== undefined && candidate.depth < depth) return candidate;
  }
  return undefined;
}
