import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import type { ProjectDto } from '@evidgate/sdk';

import { SessionStore } from '../../../core/session/session.store';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';

/** Step 1 once the project exists: what the server holds about it, with nothing to edit. */
@Component({
  selector: 'app-onboarding-project-facts',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4) text-sm' },
  template: `
    <p class="m-0 text-muted-foreground">{{ createdLabel }}</p>
    <dl class="hlm-field-grid m-0">
      @if (organisation(); as name) {
        <div>
          <dt>{{ organisationLabel }}</dt>
          <dd>
            <bdi>{{ name }}</bdi>
          </dd>
        </div>
      }
      <div>
        <dt>{{ projectLabel }}</dt>
        <dd class="wrap-anywhere">
          <bdi>{{ name() }}</bdi> · <bdi>{{ slug() }}</bdi>
        </dd>
      </div>
      <div class="hlm-field-wide">
        <dt>{{ identifierLabel }}</dt>
        <dd class="wrap-anywhere">
          <bdi class="font-mono">{{ project().id }}</bdi>
        </dd>
      </div>
    </dl>
  `,
})
export class CreatedProjectFactsComponent {
  private readonly session = inject(SessionStore);

  readonly project = input.required<ProjectDto>();

  protected readonly organisation = computed(() =>
    escapeFormatChars(this.session.currentOrg()?.name ?? ''),
  );
  protected readonly name = computed(() => escapeFormatChars(this.project().name));
  protected readonly slug = computed(() => escapeFormatChars(this.project().slug));

  protected readonly createdLabel = $localize`:@@onboarding.shell.project-created:Project created`;
  protected readonly organisationLabel = $localize`:@@onboarding.shell.organisation:Organisation`;
  protected readonly projectLabel = $localize`:@@onboarding.evidence.project:Project`;
  protected readonly identifierLabel = $localize`:@@onboarding.evidence.identifier:Project ID`;
}
