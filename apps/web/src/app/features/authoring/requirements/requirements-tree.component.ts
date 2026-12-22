import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import { Router } from '@angular/router';
import { REQUIREMENT_KIND_LABELS } from './requirements.copy';
import { REQUIREMENTS_EDITOR_COPY } from './requirements-editor.copy';
import type { RequirementTreeRow } from './requirements-hierarchy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';

const TYPEAHEAD_RESET_MS = 800;

interface TreeItem {
  readonly entry: RequirementTreeRow;
  /** First row under a parent that is not in the loaded window; drawn under the outside-group label. */
  readonly groupStart: boolean;
}

@Component({
  selector: 'app-requirements-tree',
  templateUrl: './requirements-tree.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementsTreeComponent {
  protected readonly requirements = inject(RequirementsStore);
  private readonly route = inject(RequirementsRoute);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly selectedId = input<string | null>(null);
  protected readonly copy = REQUIREMENTS_EDITOR_COPY;
  protected readonly kindLabels = REQUIREMENT_KIND_LABELS;
  protected readonly focusedId = signal<string | null>(null);
  private typeahead = '';
  private typeaheadAt = 0;

  protected readonly items = computed<readonly TreeItem[]>(() =>
    this.requirements.treeRows().map((entry, index, all) => ({
      entry,
      groupStart: !entry.parentLoaded && (all[index - 1]?.parentLoaded ?? true),
    })),
  );

  /** Roving tab stop: the focused row, else the selected row, else the first row. */
  protected readonly tabStopId = computed<string | null>(() => {
    const rows = this.requirements.treeRows();
    const ids = new Set(rows.map((entry) => entry.row.requirement_id));
    const focused = this.focusedId();
    if (focused !== null && ids.has(focused)) return focused;
    const selected = this.selectedId();
    if (selected !== null && ids.has(selected)) return selected;
    return rows[0]?.row.requirement_id ?? null;
  });

  protected isExpanded(id: string): boolean {
    return this.requirements.expanded().includes(id);
  }

  protected open(id: string): void {
    const commands = this.route.commands('requirements', id);
    if (commands) void this.router.navigate(commands);
  }

  protected keydown(event: KeyboardEvent, entry: RequirementTreeRow): void {
    if (event.isComposing || event.ctrlKey || event.metaKey || event.altKey) return;
    const rows = this.requirements.treeRows();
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
