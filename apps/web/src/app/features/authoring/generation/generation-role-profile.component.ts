// Which role prompt this run uses, and the one-run note added to it. Choosing needs no save
// permission; an unusable choice is named and kept until the user changes it.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  resource,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { GenerationFlowStore } from './generation-flow.store';
import { blockingText } from './generation-messages';
import type { BlockingKind, SelectionField } from './generation-models';
import {
  DEFAULT_PROFILE_KEY,
  DEFAULT_PROFILE_LABEL,
  newerVersion,
  profileKey,
  profileLabel,
  profileOptions,
  RUN_NOTE_LIMIT,
  type ProfileIssue,
  type ProfileOption,
} from './generation-profile';

const ISSUE_TEXT: Readonly<Record<ProfileIssue, string>> = {
  wrong_kind: $localize`:@@authoring.generation.profile-issue-kind:The chosen role profile does not allow this output kind. Choose another one.`,
  retired: $localize`:@@authoring.generation.profile-issue-retired:The chosen role profile is retired. Choose another one.`,
  gone: $localize`:@@authoring.generation.profile-issue-gone:The chosen role profile no longer exists. Choose another one.`,
};

/** A server refusal of one of these means the catalogue on screen is out of date. */
const STALE_CATALOGUE: Partial<Record<BlockingKind, true>> = {
  profile_not_found: true,
  profile_retired: true,
  output_kind_not_allowed: true,
};

@Component({
  selector: 'app-generation-role-profile',
  imports: [
    RouterLink,
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    FieldFeedbackComponent,
    RequestStateComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation-role-profile.component.html',
  host: { class: 'block min-w-0' },
})
export class GenerationRoleProfileComponent {
  private readonly data = inject(RoleProfilesDataService);
  private readonly session = inject(SessionStore);
  protected readonly flow = inject(GenerationFlowStore);

  readonly profilesRoute = input.required<readonly string[]>();

  protected readonly limit = RUN_NOTE_LIMIT;
  protected readonly defaultKey = DEFAULT_PROFILE_KEY;
  protected readonly defaultLabel = DEFAULT_PROFILE_LABEL;
  protected readonly loadingLabel = $localize`:@@authoring.generation.profile-loading:Loading role profiles`;
  protected readonly canRead = computed(() => this.session.has('authoring:read'));

  protected readonly read = resource({
    params: () => (this.canRead() ? (this.flow.projectId() ?? undefined) : undefined),
    loader: async ({ params, abortSignal }) => {
      const [custom, seeds] = await Promise.all([
        this.data.listAll(params, abortSignal),
        this.data.seeds(null, abortSignal),
      ]);
      return { custom, seeds };
    },
  });
  protected readonly status = computed<'loading' | 'ready' | 'error'>(() => {
    if (this.read.error() !== undefined) return 'error';
    return this.flow.catalogue() === null && this.read.isLoading() ? 'loading' : 'ready';
  });
  protected readonly failure = computed(() => {
    const failure = this.read.error();
    return isApiRequestError(failure) ? failure.error : null;
  });

  private readonly listed = computed<readonly ProfileOption[]>(() => {
    const catalogue = this.flow.catalogue();
    return catalogue === null ? [] : profileOptions(catalogue, this.flow.outputKind());
  });
  protected readonly selectedKey = computed(() => {
    const choice = this.flow.profile();
    return choice === null ? DEFAULT_PROFILE_KEY : profileKey(choice.ref);
  });
  /** The chosen version stays listed even when the catalogue has moved past it. */
  protected readonly options = computed<readonly ProfileOption[]>(() => {
    const listed = this.listed();
    const choice = this.flow.profile();
    if (choice === null || listed.some((option) => option.key === this.selectedKey()))
      return listed;
    return [
      ...listed,
      { key: this.selectedKey(), choice, retired: this.flow.profileIssue() === 'retired' },
    ];
  });
  protected readonly empty = computed(
    () => this.canRead() && this.flow.catalogue() !== null && this.listed().length === 0,
  );
  protected readonly newer = computed(() =>
    newerVersion(this.flow.profile(), this.flow.catalogue()),
  );

  /** Why the controls cannot be used at all; `null` when they can. */
  protected readonly locked = computed(() => {
    if (!this.flow.canGenerate()) {
      return $localize`:@@authoring.generation.profile-locked-permission:You do not have permission to generate (authoring:generate), so the role profile cannot be chosen.`;
    }
    if (this.flow.narrow()) {
      return $localize`:@@authoring.generation.profile-locked-narrow:Choosing a role profile needs a larger screen.`;
    }
    const kind = this.flow.blocking()?.kind;
    if (kind === 'opt_in_off' || kind === 'opt_in_pending' || kind === 'opt_in_unavailable') {
      return $localize`:@@authoring.generation.profile-locked-opt-in:AI is not enabled for this organization, so the role profile cannot be changed.`;
    }
    return null;
  });
  protected readonly disabled = computed(() => this.locked() !== null || this.flow.submitting());

  private readonly feedback = createFormFeedback([
    {
      id: 'generation-profile',
      label: $localize`:@@authoring.generation.profile-label:Role profile`,
      error: () => {
        const issue = this.flow.profileIssue();
        return issue === null ? this.refusal('role_profile') : ISSUE_TEXT[issue];
      },
    },
    {
      id: 'generation-run-note',
      label: $localize`:@@authoring.generation.run-note-label:One-run note (optional)`,
      describedBy: 'generation-run-note-help generation-run-note-count',
      error: () =>
        this.flow.noteTooLong()
          ? blockingText('note_too_long', this.flow.locale())
          : this.refusal('run_note'),
    },
  ]);
  protected readonly profileField = this.feedback.fields[0]!;
  protected readonly noteField = this.feedback.fields[1]!;

  protected readonly labelOf = (key: string): string => {
    if (key === DEFAULT_PROFILE_KEY) return DEFAULT_PROFILE_LABEL;
    const option = this.options().find((entry) => entry.key === key);
    return option === undefined ? key : profileLabel(option.choice);
  };
  protected readonly profileLabel = profileLabel;

  constructor() {
    // These errors describe a value already chosen or typed, so they need no first blur.
    this.profileField.blur();
    this.noteField.blur();
    effect(() => {
      if (!this.read.hasValue()) return;
      const catalogue = this.read.value();
      untracked(() => this.flow.setCatalogue(catalogue));
    });
    effect(() => {
      const kind = this.flow.blocking()?.kind;
      if (kind !== undefined && STALE_CATALOGUE[kind]) untracked(() => this.read.reload());
    });
  }

  protected choose(key: unknown): void {
    if (this.disabled()) return;
    if (key === DEFAULT_PROFILE_KEY) {
      this.flow.setProfile(null);
      return;
    }
    const option = this.options().find((entry) => entry.key === key);
    if (option !== undefined && !option.retired) this.flow.setProfile(option.choice);
  }

  protected typeNote(event: Event): void {
    if (event.target instanceof HTMLTextAreaElement) this.flow.setRunNote(event.target.value);
  }

  private refusal(field: SelectionField): string | null {
    const blocking = this.flow.blocking();
    return blocking?.field === field ? blockingText(blocking.kind, this.flow.locale()) : null;
  }
}
