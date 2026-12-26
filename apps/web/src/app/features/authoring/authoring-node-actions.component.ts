import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import type { NodeDto } from '@evidgate/sdk';
import { HlmDropdownMenuImports } from '@evidgate/ui/dropdown-menu';

import { RowActionComponent } from '../../shared/ui/data-table/row-action.component';
import { CHILD_KIND, TREE_WRITE_COPY } from './authoring-tree-write.copy';

export type NodeAction = 'add' | 'rename' | 'up' | 'down' | 'delete';

export interface ChosenNodeAction {
  readonly action: NodeAction;
  readonly node: NodeDto;
  /** The button that opened the menu, so a closed dialog can give focus back to it. */
  readonly opener: HTMLElement;
}

/** The writes one tree row offers, behind a single menu button. */
@Component({
  selector: 'app-authoring-node-actions',
  imports: [HlmDropdownMenuImports, RowActionComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'inline-flex shrink-0 self-center' },
  template: `
    <button
      #trigger
      appRowAction
      type="button"
      [icon]="'lucideEllipsis'"
      [label]="label()"
      [attr.aria-label]="label()"
      [attr.data-node-actions]="node().node_id"
      [hlmDropdownMenuTrigger]="menu"
    ></button>
    <ng-template #menu>
      <hlm-dropdown-menu class="min-w-max [&_button]:justify-start [&_button]:text-start">
        @if (childKind(); as kind) {
          <button
            hlmDropdownMenuItem
            type="button"
            data-node-add
            (triggered)="emit('add', trigger.nativeElement)"
          >
            {{ copy.add[kind] }}
          </button>
        }
        <button
          hlmDropdownMenuItem
          type="button"
          data-node-rename
          (triggered)="emit('rename', trigger.nativeElement)"
        >
          {{ copy.rename }}
        </button>
        <button
          hlmDropdownMenuItem
          type="button"
          data-node-up
          [disabled]="first() || busy()"
          (triggered)="emit('up', trigger.nativeElement)"
        >
          {{ copy.moveUp }}
        </button>
        <button
          hlmDropdownMenuItem
          type="button"
          data-node-down
          [disabled]="last() || busy()"
          (triggered)="emit('down', trigger.nativeElement)"
        >
          {{ copy.moveDown }}
        </button>
        <button
          hlmDropdownMenuItem
          type="button"
          data-node-delete
          [variant]="'destructive'"
          (triggered)="emit('delete', trigger.nativeElement)"
        >
          {{ copy.delete }}
        </button>
      </hlm-dropdown-menu>
    </ng-template>
  `,
  styles: `
    @media (pointer: coarse) {
      button[appRowAction] {
        min-inline-size: var(--eg-control-touch);
        min-block-size: var(--eg-control-touch);
      }
    }
  `,
})
export class AuthoringNodeActionsComponent {
  readonly node = input.required<NodeDto>();
  /** First of its level: nothing to move above. */
  readonly first = input(false);
  /** Last of its level with no further page: nothing to move below. */
  readonly last = input(false);
  readonly busy = input(false);
  readonly requested = output<ChosenNodeAction>();
  protected readonly copy = TREE_WRITE_COPY;
  protected readonly childKind = computed(() => CHILD_KIND[this.node().kind]);
  protected readonly label = computed(() => this.copy.actions(this.node().title));

  protected emit(action: NodeAction, opener: HTMLElement): void {
    this.requested.emit({ action, node: this.node(), opener });
  }
}
