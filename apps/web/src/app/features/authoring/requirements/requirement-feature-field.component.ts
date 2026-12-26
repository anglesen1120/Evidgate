import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  input,
  linkedSignal,
  output,
  resource,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmLabel } from '@evidgate/ui/label';

import { isApiRequestError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import type { FieldFeedback } from '../../../shared/forms/form-feedback';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementFeatureDialogComponent } from './requirement-feature-dialog.component';
import type { RequirementScope } from './requirements.model';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

/** The requirement's feature: shown by its place in the tree and changed by picking from it. */
@Component({
  selector: 'app-requirement-feature-field',
  imports: [
    HlmButton,
    HlmLabel,
    FieldFeedbackComponent,
    FieldHintComponent,
    RequirementFeatureDialogComponent,
  ],
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-field-hint
      class="max-lg:[&_button]:size-(--eg-control-touch)"
      [label]="copy.featureLabel"
      [text]="copy.featureHint"
      [descriptionId]="field().hintId"
    >
      <span hlmLabel [id]="labelId()">{{ copy.featureLabel }}</span>
    </app-field-hint>
    <p class="m-0 text-sm wrap-anywhere" data-feature-current [id]="valueId()">
      @if (value() === '') {
        <span class="text-muted-foreground">{{ copy.featureNone }}</span>
      } @else if (names(); as segments) {
        @for (segment of segments; track $index; let last = $last) {
          <bdi>{{ segment }}</bdi>
          @if (!last) {
            <span aria-hidden="true"> / </span>
          }
        }
      } @else if (failure(); as text) {
        <span role="status">{{ text }}</span>
      } @else {
        <span role="status">{{ copy.featureLoading }}</span>
      }
    </p>
    <div class="flex min-w-0 flex-wrap gap-(--eg-space-2)">
      @if (!readonly()) {
        <button
          #chooseButton
          hlmBtn
          type="button"
          class="h-auto max-w-full whitespace-normal max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
          data-feature-choose
          [variant]="'outline'"
          [id]="field().id"
          [attr.aria-describedby]="describedBy()"
          (click)="open.set(true)"
          (blur)="field().blur()"
        >
          {{ value() === '' ? copy.featureChoose : copy.featureChange }}
        </button>
        @if (value() !== '') {
          <button
            hlmBtn
            type="button"
            class="h-auto max-w-full whitespace-normal max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
            data-feature-clear
            [variant]="'ghost'"
            (click)="choose('')"
          >
            {{ copy.featureClear }}
          </button>
        }
      }
      @if (retryable()) {
        <button
          hlmBtn
          type="button"
          class="max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
          data-feature-retry
          [variant]="'ghost'"
          [attr.aria-disabled]="retryReady() ? null : true"
          (click)="retry()"
        >
          {{ retryReady() ? copy.featureRetry : copy.featureRetryWait }}
        </button>
      }
    </div>
    <app-field-feedback [field]="field()" />
    @if (open()) {
      <app-requirement-feature-dialog
        [scope]="scope()"
        [selected]="value() || null"
        (picked)="choose($event)"
        (closed)="close()"
      />
    }
  `,
})
export class RequirementFeatureFieldComponent {
  private readonly authoring = inject(AuthoringDataService);
  private readonly injector = inject(Injector);
  readonly field = input.required<FieldFeedback>();
  readonly scope = input.required<RequirementScope>();
  readonly value = input.required<string>();
  readonly readonly = input(false);
  /** Changes when another requirement is opened, which closes the picker. */
  readonly resetKey = input<string | null>(null);
  readonly valueChange = output<string>();

  protected readonly copy = copy;
  private readonly chooseButton = viewChild<ElementRef<HTMLButtonElement>>('chooseButton');
  protected readonly open = linkedSignal({ source: this.resetKey, computation: () => false });
  protected readonly labelId = computed(() => `${this.field().id}-label`);
  protected readonly valueId = computed(() => `${this.field().id}-value`);
  protected readonly describedBy = computed(() =>
    [this.labelId(), this.valueId(), this.field().hintId, this.field().describedBy()]
      .filter(Boolean)
      .join(' '),
  );

  private readonly wait = createRetryAfterWait();
  protected readonly retryReady = this.wait.ready;
  protected readonly selection = resource({
    params: () => {
      const nodeId = this.value();
      return nodeId ? { projectId: this.scope().projectId, nodeId } : undefined;
    },
    loader: async ({ params, abortSignal }) => {
      try {
        return await this.authoring.listTree(
          params.projectId,
          { nodeId: params.nodeId },
          abortSignal,
        );
      } catch (error) {
        if (isApiRequestError(error)) this.wait.start(error.error.retryAfterSeconds);
        throw error;
      }
    },
  });
  /** Root-first titles down to the chosen node; `null` while it is read or unreadable. */
  protected readonly names = computed(() => {
    const page = this.selection.hasValue() ? this.selection.value() : null;
    const node = page?.node;
    if (!node || node.node_id !== this.value()) return null;
    const above = (page.path ?? []).filter((entry) => entry.node_id !== node.node_id);
    return [...above.map((entry) => entry.title), node.title];
  });
  private readonly error = computed(() => {
    const error = this.selection.error();
    return isApiRequestError(error) ? error.error : null;
  });
  protected readonly failure = computed(() => {
    if (this.selection.isLoading() || this.selection.status() === 'idle') return null;
    return this.error()?.kind === 'not_found' || !this.error()
      ? copy.featureGone
      : copy.featureFailed;
  });
  protected readonly retryable = computed(
    () => this.value() !== '' && this.selection.status() === 'error' && !!this.error()?.retryable,
  );

  protected retry(): void {
    if (!this.wait.ready()) return;
    this.wait.clear();
    this.selection.reload();
  }

  protected choose(nodeId: string): void {
    this.open.set(false);
    if (nodeId !== this.value()) this.valueChange.emit(nodeId);
    this.focusChooser();
  }

  protected close(): void {
    this.open.set(false);
    this.focusChooser();
  }

  private focusChooser(): void {
    afterNextRender(() => this.chooseButton()?.nativeElement.focus(), { injector: this.injector });
  }
}
