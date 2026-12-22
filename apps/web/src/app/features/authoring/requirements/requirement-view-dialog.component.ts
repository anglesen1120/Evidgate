import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  resource,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { type RequirementKind } from './requirements.model';
import { REQUIREMENT_KIND_LABELS } from './requirements.copy';
import { REQUIREMENTS_LIST_COPY } from './requirements-list.copy';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { REQUIREMENT_VIEW_DIALOG_COPY } from './requirement-view-dialog.copy';

@Component({
  selector: 'app-requirement-view-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
    RequestStateComponent,
    RouterLink,
  ],
  templateUrl: './requirement-view-dialog.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementViewDialogComponent {
  private readonly data = inject(RequirementsDataService);
  protected readonly route = inject(RequirementsRoute);
  readonly requirementId = input.required<string>();
  readonly closed = output<void>();

  protected readonly copy = REQUIREMENTS_LIST_COPY.dialog;
  protected readonly listCopy = REQUIREMENTS_LIST_COPY;
  protected readonly kindLabels = REQUIREMENT_KIND_LABELS;
  protected readonly dialogCopy = REQUIREMENT_VIEW_DIALOG_COPY;

  private readonly params = computed(() => {
    const scope = this.route.scope();
    return scope ? { projectId: scope.projectId, requirementId: this.requirementId() } : undefined;
  });

  protected readonly requirement = resource({
    params: this.params,
    loader: ({ params, abortSignal }) =>
      this.data.getRequirement(params.projectId, params.requirementId, abortSignal),
  });

  protected readonly apiError = computed<ApiError | null>(() => {
    const failure = this.requirement.error();
    return isApiRequestError(failure) ? failure.error : null;
  });

  // value() throws while the resource is in its error state.
  protected readonly view = computed(() =>
    this.requirement.hasValue() ? this.requirement.value().view : null,
  );

  protected kindLabel(kind: string): string {
    return this.kindLabels[kind as RequirementKind] ?? kind;
  }

  protected close(): void {
    this.closed.emit();
  }
}
