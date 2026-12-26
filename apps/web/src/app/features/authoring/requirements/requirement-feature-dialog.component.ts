import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  type OnInit,
} from '@angular/core';
import { Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { AuthoringTreePaneComponent } from '../authoring-tree-pane.component';
import { AUTHORING_TREE_COPY } from '../authoring-tree.copy';
import { AuthoringStore } from '../authoring.store';
import type { RequirementScope } from './requirements.model';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

/** The feature tree in a dialog, so a requirement picks a node by its name and place. */
@Component({
  selector: 'app-requirement-feature-dialog',
  imports: [HlmButton, HlmDialogImports, RequestStateComponent, AuthoringTreePaneComponent],
  providers: [AuthoringStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="'open'"
      [aria-modal]="true"
      [autoFocus]="true"
      [restoreFocus]="false"
      (closed)="closed.emit()"
    >
      <hlm-dialog-content *hlmDialogPortal [size]="'md'" [showCloseButton]="false">
        <header hlmDialogHeader>
          <h3 hlmDialogTitle>{{ copy.pickerTitle }}</h3>
          <p hlmDialogDescription>{{ copy.pickerBody }}</p>
        </header>
        <p id="authoring-tree-keyboard" class="sr-only">{{ keyboardHelp }}</p>
        <div class="max-h-[60dvh] min-h-0 min-w-0 overflow-y-auto" data-feature-tree>
          <app-request-state
            [status]="status()"
            [error]="store.roots().error"
            [empty]="store.roots().items.length === 0"
            [emptyTitle]="copy.pickerEmptyTitle"
            [emptyDescription]="canCreate() ? copy.pickerEmptyBody : copy.pickerEmptyReader"
            [emptyActionLabel]="canCreate() ? copy.pickerCreateFirst : undefined"
            [retryEligible]="wait.ready()"
            (emptyAction)="createFirst()"
            (retry)="retry()"
          >
            <app-authoring-tree-pane
              [projectId]="scope().projectId"
              [roots]="store.roots()"
              [children]="store.children()"
              [selectedNodeId]="selected()"
              [expanded]="expanded()"
              (expandedChange)="expanded.set($event)"
              (selectNode)="picked.emit($event)"
              (expand)="expand($event)"
              (loadMore)="loadMore($event)"
            />
          </app-request-state>
        </div>
        <footer hlmDialogFooter>
          <button
            hlmBtn
            type="button"
            class="pointer-coarse:min-h-(--eg-control-touch)"
            data-feature-cancel
            [variant]="'outline'"
            (click)="closed.emit()"
          >
            {{ copy.cancel }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class RequirementFeatureDialogComponent implements OnInit {
  protected readonly store = inject(AuthoringStore);
  private readonly router = inject(Router);
  private readonly session = inject(SessionStore);
  readonly scope = input.required<RequirementScope>();
  readonly selected = input<string | null>(null);
  readonly picked = output<string>();
  readonly closed = output<void>();

  protected readonly copy = copy;
  protected readonly keyboardHelp = AUTHORING_TREE_COPY.keyboard;
  protected readonly expanded = signal<ReadonlySet<string>>(new Set<string>());
  protected readonly wait = createRetryAfterWait();
  protected readonly canCreate = computed(() => this.session.has('authoring:write'));
  protected readonly status = computed<'loading' | 'ready' | 'error'>(() => {
    const roots = this.store.roots();
    if (roots.items.length > 0 || roots.status === 'ready') return 'ready';
    return roots.status === 'error' ? 'error' : 'loading';
  });

  constructor() {
    effect(() => {
      const seconds = this.store.roots().error?.retryAfterSeconds ?? null;
      untracked(() => this.wait.start(seconds));
    });
  }

  ngOnInit(): void {
    void this.store.init(this.scope().projectId);
  }

  protected retry(): void {
    void this.store.retryTree();
  }

  protected expand(nodeId: string): void {
    void this.store.expand(nodeId);
  }

  protected loadMore(parentId: string | null): void {
    void this.store.loadMoreChildren(parentId);
  }

  protected createFirst(): void {
    const { orgId, projectId } = this.scope();
    this.closed.emit();
    void this.router.navigate(['/orgs', orgId, 'projects', projectId, 'authoring']);
  }
}
