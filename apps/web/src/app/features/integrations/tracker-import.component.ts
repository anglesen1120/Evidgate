import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { RetryAfterComponent } from '../../shared/ui/conflict/retry-after.component';
import { FieldHintComponent } from '../../shared/ui/forms/field-hint.component';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { SectionHeaderComponent } from '../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { TrackerImportPreviewComponent } from './tracker-import-preview.component';
import { TrackerImportResultComponent } from './tracker-import-result.component';
import {
  importFailureMessage,
  TRACKER_FILTER_FIELDS,
  TrackerImportStore,
  type TrackerDraftField,
  type TrackerFocusTarget,
} from './tracker-import.store';

/** Buttons outside this template that a retry returns focus to. */
const BUTTON_FOCUS: readonly (readonly [TrackerFocusTarget, string])[] = [
  ['preview-button', '[data-preview]'],
  ['more-button', '[data-show-more]'],
  ['import-button', '[data-import]'],
  ['continue-button', '[data-continue]'],
];

type FilterField = (typeof TRACKER_FILTER_FIELDS)['jira_cloud' | 'linear'][number];

let nextFormId = 0;

/** Closed until asked: no provider is called before the writer presses `Import from …`. */
@Component({
  selector: 'app-tracker-import',
  imports: [
    FieldHintComponent,
    HlmButton,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    InlineFeedbackComponent,
    RetryAfterComponent,
    SectionHeaderComponent,
    TrackerImportPreviewComponent,
    TrackerImportResultComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-4)' },
  template: `
    @let copy = store.copy();
    <div #heading tabindex="-1">
      <app-section-header [title]="copy.importTitle" [headingLevel]="3" [size]="'subsection'" />
    </div>
    @if (!store.open()) {
      <button
        hlmBtn
        data-open-import
        type="button"
        [variant]="'outline'"
        class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
        (click)="openForm()"
      >
        {{ copy.importFrom }}
      </button>
    } @else {
      @if (store.resourcesLoading()) {
        <p class="m-0 text-muted-foreground" data-resources-loading>
          {{ copy.form.loadingResources }}
        </p>
      }
      @if (store.resourcesFailure()) {
        <app-inline-feedback
          data-resources-error
          [tone]="'destructive'"
          [title]="resourcesMessage()"
          [announcement]="'off'"
          [actionLabel]="copy.sync.retry"
          [actionDisabled]="store.waiting()"
          (action)="retryResources()"
        />
      }
      @if (store.resources(); as resources) {
        @if (resources.length === 0) {
          <app-inline-feedback
            data-no-resources
            [tone]="'info'"
            [title]="copy.form.noResources"
            [announcement]="'off'"
          />
        } @else {
          <form
            class="grid min-w-0 gap-(--eg-space-4)"
            novalidate
            (submit)="requestPreview($event)"
          >
            <div class="grid min-w-0 items-start gap-(--eg-space-4) md:grid-cols-2">
              <div class="grid min-w-0 gap-(--eg-space-2)">
                <label hlmLabel [for]="fieldId('resource_id')">{{ copy.form.resource }}</label>
                <hlm-select
                  [value]="store.draft().resource_id || null"
                  [itemToString]="resourceName"
                  [disabled]="store.importing()"
                  (valueChange)="chooseResource($event)"
                >
                  <hlm-select-trigger
                    class="min-h-(--eg-control-touch) w-full min-w-0"
                    [buttonId]="fieldId('resource_id')"
                    [aria-invalid]="resourceError() !== null"
                    [aria-describedby]="
                      resourceError() === null ? null : fieldId('resource_id') + '-error'
                    "
                  >
                    <hlm-select-value [placeholder]="copy.form.selectPlaceholder" />
                  </hlm-select-trigger>
                  <hlm-select-content *hlmSelectPortal [aria-label]="copy.form.resource">
                    @for (resource of resources; track resource.id) {
                      <hlm-select-item [value]="resource.id">
                        <bdi class="wrap-anywhere">{{ resource.name }}</bdi>
                      </hlm-select-item>
                    }
                  </hlm-select-content>
                </hlm-select>
                @if (resourceError(); as message) {
                  <p
                    class="m-0 text-sm text-destructive wrap-anywhere"
                    [attr.data-field-error]="'resource_id'"
                    [id]="fieldId('resource_id') + '-error'"
                  >
                    {{ message }}
                  </p>
                }
              </div>
              @for (field of fields(); track field.key) {
                <div class="grid min-w-0 gap-(--eg-space-2)">
                  <app-field-hint
                    [label]="field.label"
                    [text]="field.hint"
                    [descriptionId]="fieldId(field.key) + '-hint'"
                  >
                    <label hlmLabel [for]="fieldId(field.key)"
                      >{{ field.label }}
                      <span class="font-normal text-muted-foreground">{{
                        copy.form.optional
                      }}</span></label
                    >
                  </app-field-hint>
                  <input
                    hlmInput
                    type="text"
                    maxlength="200"
                    autocomplete="off"
                    class="min-h-(--eg-control-touch) w-full min-w-0"
                    [id]="fieldId(field.key)"
                    [attr.data-field]="field.key"
                    [value]="store.draft()[field.key]"
                    [readOnly]="store.importing()"
                    [attr.aria-invalid]="errorOf(field.key) === null ? null : 'true'"
                    [forceInvalid]="errorOf(field.key) !== null"
                    [aria-describedby]="describedBy(field.key, field.hint)"
                    (input)="typed(field.key, $event)"
                  />
                  @if (errorOf(field.key); as message) {
                    <p
                      class="m-0 text-sm text-destructive wrap-anywhere"
                      [attr.data-field-error]="field.key"
                      [id]="fieldId(field.key) + '-error'"
                    >
                      {{ message }}
                    </p>
                  }
                </div>
              }
            </div>
            <button
              hlmBtn
              data-preview
              type="submit"
              [variant]="'outline'"
              class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
              [attr.aria-disabled]="store.blocked()"
            >
              {{
                store.pending() === 'preview' ? copy.preview.previewing : copy.preview.previewButton
              }}
            </button>
          </form>
        }
      }
      @if (store.preview() && !store.result()) {
        <app-tracker-import-preview />
      }
      @if (store.result()) {
        <app-tracker-import-result />
      }
      @if (panel(); as failure) {
        @if (failure.refusal.kind === 'throttled') {
          <app-retry-after
            data-import-error
            [retryAfterSeconds]="failure.refusal.retryAfterSeconds"
            [retryEligible]="!store.waiting()"
            [busy]="store.pending() !== null"
            (retry)="retry()"
          />
        } @else {
          <app-inline-feedback
            data-import-error
            [tone]="'destructive'"
            [title]="panelMessage()"
            [announcement]="'off'"
          />
        }
      }
    }
  `,
})
export class TrackerImportComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly store = inject(TrackerImportStore);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  private readonly idPrefix = `tracker-import-${nextFormId++}`;

  protected readonly fields = computed(() => {
    const provider = this.store.provider();
    const copy = this.store.copy().form;
    const labels: Readonly<Record<FilterField, string>> = {
      project_ref: copy.projectRef,
      epic_ref: copy.epicRef,
      query: copy.query,
      acceptance_field: copy.acceptanceField,
      cycle_ref: copy.cycleRef,
      bug_label: copy.bugLabel,
    };
    const hints: Partial<Record<FilterField, string>> = {
      acceptance_field: copy.acceptanceHint,
      bug_label: copy.bugLabelHint,
    };
    return TRACKER_FILTER_FIELDS[provider].map((key: FilterField) => ({
      key,
      label: labels[key],
      hint: hints[key],
    }));
  });
  /** The refused member, when the form shows it; its message then sits under the field. */
  private readonly refusedField = computed(() => {
    const failure = this.store.failure();
    if (!failure?.field) return null;
    const shown: readonly TrackerDraftField[] = [
      'resource_id',
      ...TRACKER_FILTER_FIELDS[this.store.provider()],
    ];
    const kind = failure.refusal.kind;
    const fieldKind = kind === 'invalid_filter' || kind === 'not_offered' || kind === 'too_large';
    return fieldKind && shown.includes(failure.field) ? failure.field : null;
  });
  protected readonly resourceError = computed(() =>
    this.store.resourceMissing()
      ? this.store.copy().form.chooseResource
      : this.errorOf('resource_id'),
  );
  protected readonly panel = computed(() =>
    this.refusedField() === null ? this.store.failure() : null,
  );
  protected readonly panelMessage = computed(() => {
    const failure = this.store.failure();
    return failure ? importFailureMessage(failure, this.store.copy()) : '';
  });
  protected readonly resourcesMessage = computed(() => {
    const refusal = this.store.resourcesFailure();
    return refusal
      ? importFailureMessage({ action: 'preview', refusal, field: null }, this.store.copy())
      : '';
  });
  protected readonly resourceName = (value: unknown): string =>
    this.store.resources()?.find((resource) => resource.id === value)?.name ?? '';

  constructor() {
    afterRenderEffect(() => {
      this.store.open();
      // The retry panel unmounts while `pending` changes, so the effect must re-run then.
      this.store.pending();
      this.store.failure();
      if (this.store.takeFocus('section')) this.heading().nativeElement.focus();
      for (const [target, selector] of BUTTON_FOCUS) {
        if (this.store.takeFocus(target)) {
          this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus();
        }
      }
    });
  }

  protected fieldId(field: TrackerDraftField): string {
    return `${this.idPrefix}-${field}`;
  }

  protected errorOf(field: TrackerDraftField): string | null {
    const failure = this.store.failure();
    return failure && this.refusedField() === field
      ? importFailureMessage(failure, this.store.copy())
      : null;
  }

  protected describedBy(field: TrackerDraftField, hint: string | undefined): string | null {
    const ids = [
      hint === undefined ? null : `${this.fieldId(field)}-hint`,
      this.errorOf(field) === null ? null : `${this.fieldId(field)}-error`,
    ].filter((id) => id !== null);
    return ids.length > 0 ? ids.join(' ') : null;
  }

  protected openForm(): void {
    if (this.policy.allowsMutation()) this.store.openForm();
  }

  protected chooseResource(value: unknown): void {
    if (typeof value === 'string') this.store.edit('resource_id', value);
  }

  protected typed(field: TrackerDraftField, event: Event): void {
    if (event.target instanceof HTMLInputElement) this.store.edit(field, event.target.value);
  }

  protected requestPreview(event: Event): void {
    event.preventDefault();
    if (this.policy.allowsMutation()) void this.store.requestPreview();
  }

  protected retryResources(): void {
    if (!this.policy.allowsMutation()) return;
    // The error panel leaves while the list loads; the heading stays, so focus moves there.
    this.heading().nativeElement.focus();
    this.store.retryResources();
  }

  protected retry(): void {
    if (this.policy.allowsMutation()) void this.store.retry();
  }
}
