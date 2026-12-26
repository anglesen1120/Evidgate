import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  linkedSignal,
  output,
  untracked,
  viewChild,
} from '@angular/core';
import type { NodeDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import type { ApiError } from '../../core/http/api-error';
import { FieldFeedbackComponent } from '../../shared/forms/field-feedback.component';
import { createFormFeedback } from '../../shared/forms/form-feedback';
import { RetryAfterComponent } from '../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { codePoints } from './editor/editor.model';
import { CHILD_KIND, TREE_WRITE_COPY, treeWriteMessage } from './authoring-tree-write.copy';
import {
  AuthoringTreeWriteStore,
  type TreeChange,
  type TreeEdit,
} from './authoring-tree-write.store';

const TITLE_LIMIT = 200;

function titleProblem(value: string): string | null {
  if (!value.trim()) return TREE_WRITE_COPY.nameRequired;
  return codePoints(value.trim(), TITLE_LIMIT) > TITLE_LIMIT ? TREE_WRITE_COPY.nameInvalid : null;
}

/** The dialog for one tree edit: name a new node, create the first feature, rename or delete. */
@Component({
  selector: 'app-authoring-tree-write-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    HlmInput,
    HlmLabel,
    FieldFeedbackComponent,
    InlineFeedbackComponent,
    RetryAfterComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="'open'"
      [role]="deleting() ? 'alertdialog' : 'dialog'"
      [aria-modal]="true"
      [autoFocus]="deleting() ? '[data-tree-write-cancel]' : 'input'"
      [restoreFocus]="false"
      [disableClose]="writes.busy()"
      [closeOnOutsidePointerEvents]="false"
      (closed)="cancel()"
    >
      <hlm-dialog-content *hlmDialogPortal [size]="'md'" [showCloseButton]="false">
        <header hlmDialogHeader>
          <h2 hlmDialogTitle class="wrap-anywhere">{{ heading() }}</h2>
          @if (description(); as text) {
            <p hlmDialogDescription class="wrap-anywhere">{{ text }}</p>
          }
        </header>
        <form
          novalidate
          class="grid min-w-0 gap-(--eg-space-4)"
          data-tree-write-form
          (submit)="$event.preventDefault(); submit()"
        >
          @for (field of fields(); track field.feedback.id) {
            <div class="grid min-w-0 gap-(--eg-space-2)">
              <label hlmLabel [for]="field.feedback.id">{{ field.label }}</label>
              <input
                hlmInput
                #nameInput
                type="text"
                autocomplete="off"
                aria-required="true"
                class="pointer-coarse:min-h-(--eg-control-touch)"
                [id]="field.feedback.id"
                [value]="field.value()"
                [readOnly]="writes.busy()"
                [attr.aria-invalid]="field.feedback.ariaInvalid()"
                [forceInvalid]="field.feedback.invalid()"
                [aria-describedby]="field.feedback.describedBy()"
                (input)="type(field.value, $event)"
                (blur)="field.feedback.blur()"
              />
              <app-field-feedback [field]="field.feedback" />
            </div>
          }
          @if (gone()) {
            <app-inline-feedback [tone]="'warning'" [title]="copy.gone" />
          }
          @if (writes.module(); as made) {
            @if (writes.activeFailure()) {
              <app-inline-feedback [tone]="'info'" [title]="copy.moduleKept(made.title)" />
            }
          }
          @if (writes.activeFailure(); as failure) {
            @if (waitKind(failure); as kind) {
              <app-retry-after
                [kind]="kind"
                [retryAfterSeconds]="failure.retryAfterSeconds"
                [retryEligible]="writes.retryReady()"
                [busy]="writes.busy()"
                [code]="failure.code"
                [requestId]="failure.requestId"
                (retry)="retry()"
              />
            } @else {
              <app-inline-feedback
                data-tree-write-failure
                [tone]="'destructive'"
                [title]="message(failure)"
              />
            }
          }
          <footer hlmDialogFooter>
            <button
              #cancelButton
              hlmBtn
              type="button"
              data-tree-write-cancel
              class="pointer-coarse:min-h-(--eg-control-touch)"
              [variant]="'outline'"
              [disabled]="writes.busy()"
              (click)="cancel()"
            >
              {{ copy.cancel }}
            </button>
            <button
              hlmBtn
              type="submit"
              class="pointer-coarse:min-h-(--eg-control-touch)"
              data-tree-write-submit
              [variant]="deleting() ? 'destructive' : 'default'"
              [attr.aria-busy]="writes.busy()"
              [attr.aria-disabled]="writes.busy() || gone() || !writes.retryReady() ? true : null"
            >
              {{ writes.busy() ? copy.saving : submitLabel() }}
            </button>
          </footer>
        </form>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class AuthoringTreeWriteDialogComponent {
  protected readonly writes = inject(AuthoringTreeWriteStore);
  readonly edit = input.required<TreeEdit>();
  /** The finished change, or `null` when the person closed the dialog without one. */
  readonly finished = output<TreeChange | null>();
  protected readonly copy = TREE_WRITE_COPY;
  protected readonly message = treeWriteMessage;

  private readonly nameInput = viewChild<ElementRef<HTMLInputElement>>('nameInput');
  private readonly cancelButton = viewChild<ElementRef<HTMLButtonElement>>('cancelButton');

  private readonly found = computed(() => {
    const edit = this.edit();
    return edit.type === 'rename' || edit.type === 'delete' ? this.writes.find(edit.nodeId) : null;
  });
  /** The last row seen, so the heading keeps its name while the level is re-read. */
  private readonly node = linkedSignal<NodeDto | null, NodeDto | null>({
    source: this.found,
    computation: (found, previous) => found ?? previous?.value ?? null,
  });
  protected readonly gone = computed(() => {
    const type = this.edit().type;
    return (type === 'rename' || type === 'delete') && !this.writes.busy() && this.found() === null;
  });
  protected readonly deleting = computed(() => this.edit().type === 'delete');

  private readonly first = linkedSignal({
    source: this.edit,
    computation: (edit) =>
      untracked(() => (edit.type === 'rename' ? (this.writes.find(edit.nodeId)?.title ?? '') : '')),
  });
  private readonly second = linkedSignal({ source: this.edit, computation: () => '' });
  private readonly feedback = createFormFeedback([
    { id: 'tree-write-name', label: TREE_WRITE_COPY.name, error: () => titleProblem(this.first()) },
    {
      id: 'tree-write-feature',
      label: TREE_WRITE_COPY.featureName,
      error: () => titleProblem(this.second()),
    },
  ]);
  protected readonly fields = computed(() => {
    const [name, feature] = this.feedback.fields;
    const type = this.edit().type;
    if (type === 'delete' || !name || !feature) return [];
    if (type !== 'first') return [{ feedback: name, label: this.copy.name, value: this.first }];
    return [
      { feedback: name, label: this.copy.moduleName, value: this.first },
      { feedback: feature, label: this.copy.featureName, value: this.second },
    ];
  });

  protected readonly heading = computed(() => {
    const edit = this.edit();
    if (edit.type === 'first') return this.copy.firstFeature;
    if (edit.type === 'create') {
      return this.copy.add[(edit.parent && CHILD_KIND[edit.parent.kind]) ?? 'module'];
    }
    const title = this.node()?.title ?? '';
    return edit.type === 'rename' ? this.copy.renameTitle(title) : this.copy.deleteTitle(title);
  });
  protected readonly description = computed(() => {
    const edit = this.edit();
    if (edit.type === 'first') return this.copy.firstDescription;
    if (edit.type === 'delete') return this.copy.deleteBody;
    return edit.type === 'create' && edit.parent ? this.copy.under(edit.parent.title) : null;
  });
  protected readonly submitLabel = computed(() => {
    const type = this.edit().type;
    if (type === 'delete') return this.copy.delete;
    return type === 'rename' ? this.copy.save : this.copy.create;
  });

  protected waitKind(failure: ApiError): 'rate_limited' | 'unavailable' | null {
    return failure.kind === 'rate_limited' || failure.kind === 'unavailable' ? failure.kind : null;
  }

  protected type(value: { set(next: string): void }, event: Event): void {
    value.set((event.target as HTMLInputElement).value);
    this.feedback.fields.forEach((field) => field.refresh());
  }

  /** The retry panel leaves the page as the write restarts, so focus moves off it first. */
  protected retry(): void {
    (this.nameInput() ?? this.cancelButton())?.nativeElement.focus();
    void this.submit();
  }

  protected async submit(): Promise<void> {
    if (this.writes.busy() || this.gone()) return;
    const fields = this.fields();
    const names = fields.map((field) => field.value().trim());
    fields.forEach((field) => field.feedback.blur());
    if (fields.some((field) => field.feedback.invalid())) return;
    const change = await this.writes.submit(names);
    if (change === null) return;
    this.writes.close();
    this.finished.emit(change);
  }

  protected cancel(): void {
    if (this.writes.busy() || this.writes.activeEdit() === null) return;
    this.writes.close();
    this.finished.emit(null);
  }
}
