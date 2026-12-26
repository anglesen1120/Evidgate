import { DEFAULT_DIALOG_CONFIG, Dialog, DialogConfig } from '@angular/cdk/dialog';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { BrnDialogService } from '@spartan-ng/brain/dialog';

import type { ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { retryReady } from '../../../shared/time/retry-ready';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips';
import { EmptyPatternComponent, InlineFeedbackComponent } from '../../../shared/ui/states';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ScriptDetailStore } from '../data/script-detail.store';
import type { TestabilityStatus } from '../data/script-list.store';
import type { ProjectTestabilityDto } from '../data/script-model';
import { ScriptTestabilityComponent } from '../list/script-testability.component';
import { SCRIPT_COMMANDS, SCRIPT_DIALOG_COPY } from '../view/script-copy';
import { LINT_BADGES, RETIRE_REASONS, STATE_BADGES } from '../view/script-labels';
import { ScriptActionsComponent } from './script-actions.component';
import { ScriptFilesComponent } from './script-files.component';
import { ScriptOutcomeComponent } from './script-outcome.component';
import { ScriptSourceComponent } from './script-source.component';
import { ScriptStabilityComponent } from './script-stability.component';
import { ScriptStepsComponent } from './script-steps.component';

/** One generated script over the list. Its own address opens it; closing it drops the source text. */
@Component({
  selector: 'app-script-dialog',
  imports: [
    RouterLink,
    HlmButton,
    HlmDialogImports,
    AbsoluteTimeComponent,
    StatusPillComponent,
    EmptyPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ScriptActionsComponent,
    ScriptFilesComponent,
    ScriptOutcomeComponent,
    ScriptSourceComponent,
    ScriptStabilityComponent,
    ScriptStepsComponent,
    ScriptTestabilityComponent,
  ],
  // The CDK default disposes the overlay on popstate; the URL owns this dialog's life instead.
  providers: [
    ScriptDetailStore,
    Dialog,
    BrnDialogService,
    {
      provide: DEFAULT_DIALOG_CONFIG,
      useFactory: () => ({ ...new DialogConfig(), closeOnNavigation: false }),
    },
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './script-dialog.component.html',
})
export class ScriptDialogComponent {
  protected readonly store = inject(ScriptDetailStore);
  private readonly session = inject(SessionStore);

  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();
  readonly scriptId = input.required<string>();
  /** The project's measurement, read once by the list behind. */
  readonly testability = input.required<ProjectTestabilityDto | null>();
  readonly testabilityStatus = input.required<TestabilityStatus>();
  readonly testabilityError = input.required<ApiError | null>();
  readonly testabilityReload = output<void>();
  readonly dismissed = output<void>();
  /** A write was answered, or may have landed: the list behind is read again. */
  readonly changed = output<void>();

  protected readonly copy = SCRIPT_DIALOG_COPY;
  protected readonly commands = SCRIPT_COMMANDS;
  protected readonly states = STATE_BADGES;
  protected readonly lint = LINT_BADGES;
  protected readonly retireReasons = RETIRE_REASONS;
  protected readonly escape = escapeFormatChars;
  protected readonly canWrite = computed(() => this.session.has('script:generate'));
  protected readonly forbidden = computed(() => this.store.loadError()?.kind === 'forbidden');
  protected readonly ready = retryReady(this.store.loadError);
  protected readonly heading = computed(() => {
    const item = this.store.script()?.manual_case;
    return item ? `${escapeFormatChars(item.code)} · v${item.version_no}` : '';
  });

  constructor() {
    effect(() => {
      const projectId = this.projectId();
      const scriptId = this.scriptId();
      untracked(() => void this.store.open(projectId, scriptId));
    });
    effect(() => {
      const outcome = this.store.outcome();
      if (outcome && outcome.kind !== 'refused') untracked(() => this.changed.emit());
    });
    inject(DestroyRef).onDestroy(() => this.store.close());
  }
}
