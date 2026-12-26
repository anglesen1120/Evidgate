// Stage 1: the requirement text and the feature node it belongs to. Typing changes the input the
// estimate is bound to; asking to analyse only asks for an estimate and creates no generation.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  output,
  resource,
  untracked,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import { isApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { AuthoringDataService } from '../authoring-data.service';
import { featureChoices } from '../requirements/requirement-editor-choices';
import { requirementBodyCount } from '../requirements/requirement-form';
import { ATTACHMENT_NOTE_TEXT } from './generation-attachment-messages';
import { GenerationAttachmentComponent } from './generation-attachment.component';
import { canRetry } from './generation-attachment-models';
import { GenerationAttachmentStore } from './generation-attachment.store';
import { GenerationFlowStore } from './generation-flow.store';
import { blockingText } from './generation-messages';
import { GenerationRequirementPickerComponent } from './generation-requirement-picker.component';

@Component({
  selector: 'app-generation-input-stage',
  imports: [
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    RequestStateComponent,
    GenerationAttachmentComponent,
    GenerationRequirementPickerComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation-input-stage.component.html',
  host: { class: 'block min-w-0' },
})
export class GenerationInputStageComponent {
  private readonly authoring = inject(AuthoringDataService);
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly flow = inject(GenerationFlowStore);
  private readonly attachment = inject(GenerationAttachmentStore);
  private readonly session = inject(SessionStore);

  readonly estimateRequested = output<void>();

  protected readonly canListRequirements = computed(() => this.session.has('authoring:read'));

  protected readonly editable = computed(
    () => this.flow.canGenerate() && !this.flow.narrow() && !this.flow.submitting(),
  );
  protected readonly characters = computed(() => requirementBodyCount(this.flow.requirement()));
  protected readonly denied = computed(() =>
    this.flow.canGenerate()
      ? null
      : blockingText('missing_generate_permission', this.flow.locale()),
  );

  protected readonly nodes = resource({
    params: () => this.flow.projectId() ?? undefined,
    loader: ({ params, abortSignal }) => featureChoices(this.authoring, params, abortSignal),
  });
  /** A node chosen by the URL can sit deeper than the bounded tree walk; it is read by id. */
  private readonly unlistedId = computed(() => {
    const id = this.flow.featureNodeId();
    if (id === null || !this.nodes.hasValue()) return undefined;
    return this.nodes.value().some((choice) => choice.id === id) ? undefined : id;
  });
  private readonly unlisted = resource({
    params: () => {
      const project = this.flow.projectId();
      const node = this.unlistedId();
      return project === null || node === undefined ? undefined : { project, node };
    },
    loader: async ({ params, abortSignal }) => {
      const read = await this.authoring.listTree(
        params.project,
        { nodeId: params.node },
        abortSignal,
      );
      return read.node?.title ?? null;
    },
  });
  protected readonly choices = computed(() => {
    const listed = this.nodes.hasValue() ? this.nodes.value() : [];
    const id = this.unlistedId();
    if (id === undefined) return listed;
    const title = this.unlisted.hasValue() ? this.unlisted.value() : null;
    return [...listed, { id, label: title ?? `…${id.slice(-6)}` }];
  });
  protected readonly treeStatus = computed<'loading' | 'ready' | 'error'>(() => {
    if (this.nodes.error() !== undefined) return 'error';
    return this.nodes.hasValue() ? 'ready' : 'loading';
  });
  protected readonly treeError = computed(() => {
    const failure = this.nodes.error();
    return isApiRequestError(failure) ? failure.error : null;
  });
  protected readonly nodeLabel = (id: string): string =>
    this.choices().find((choice) => choice.id === id)?.label ?? id;

  protected readonly feedback = createFormFeedback([
    {
      id: 'generation-requirement',
      label: $localize`:@@authoring.generation.requirement-label:Requirement text`,
      describedBy: 'generation-requirement-count',
      // While a file is still on its way, only the attachment speaks: it may supply the text.
      error: () =>
        this.flow.requirement().trim() === '' &&
        this.flow.document() === null &&
        this.flow.requirements().length === 0 &&
        !this.flow.attachmentPending()
          ? blockingText('empty_requirement', this.flow.locale())
          : null,
    },
    {
      id: 'generation-attachment',
      label: $localize`:@@authoring.generation.attachment-field:Attachment`,
      error: () => {
        const locale = this.flow.locale();
        if (this.flow.attachmentPending()) return blockingText('attachment_pending', locale);
        // A failed file is never silently left out of the analysis.
        const problem = this.attachment.problem();
        if (this.attachment.phase() !== 'failed' || problem === null) return null;
        return ATTACHMENT_NOTE_TEXT[canRetry(problem) ? 'notReady' : 'unusable'][locale];
      },
    },
    {
      id: 'generation-node',
      label: $localize`:@@authoring.generation.node-label:Feature node`,
      error: () =>
        this.flow.featureNodeId() === null || this.flow.blocking()?.kind === 'missing_feature_node'
          ? blockingText('missing_feature_node', this.flow.locale())
          : null,
    },
  ]);
  protected readonly textField = this.feedback.fields[0]!;
  protected readonly attachmentField = this.feedback.fields[1]!;
  protected readonly nodeField = this.feedback.fields[2]!;
  protected readonly nodePlaceholder = $localize`:@@authoring.generation.node-placeholder:Select a feature node`;
  protected readonly emptyTreeTitle = $localize`:@@authoring.generation.node-empty:No feature node exists yet`;

  constructor() {
    // A node the server asked for is pointed out on its own control.
    effect(() => {
      if (this.flow.blocking()?.kind !== 'missing_feature_node') return;
      if (this.flow.featureNodeId() !== null) untracked(() => this.nodeField.blur());
    });
  }

  protected type(event: Event): void {
    if (!(event.target instanceof HTMLTextAreaElement) || !this.editable()) return;
    this.useChecklist();
    this.flow.setRequirement(event.target.value);
  }

  protected chooseNode(value: unknown): void {
    if (typeof value !== 'string' || value === this.flow.featureNodeId() || !this.editable())
      return;
    this.useChecklist();
    this.flow.setFeatureNode(value);
  }

  protected analyse(event: Event): void {
    event.preventDefault();
    if (!this.policy.allowsMutation() || !this.flow.canGenerate()) return;
    if (this.flow.preparing() || this.flow.submitting()) return;
    this.useChecklist();
    if (this.feedback.submit()) this.estimateRequested.emit();
  }

  /** Requirement input always means a checklist, whatever a test-case request selected before. */
  private useChecklist(): void {
    if (this.flow.outputKind() !== 'checklist') this.flow.setOutputKind('checklist');
  }
}
