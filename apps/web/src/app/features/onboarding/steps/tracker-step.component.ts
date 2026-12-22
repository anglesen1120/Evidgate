// Step 2: where the project's work comes from. The only tracker request made here is the
// connection list; connecting happens on the Integrations page and "Documents only" writes nothing.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  linkedSignal,
  resource,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';

import {
  TrackerDataService,
  type TrackerConnectionDto,
  trackerRefusalOf,
} from '../../../core/data/tracker-data.service';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states';

type Provider = TrackerConnectionDto['provider'];
type WorkSource = Provider | 'documents';

const PROVIDER_NAMES: Readonly<Record<Provider, string>> = {
  jira_cloud: 'Jira Cloud',
  linear: 'Linear',
};

@Component({
  selector: 'app-onboarding-tracker-step',
  imports: [HlmButton, HlmIcon, InlineFeedbackComponent, RouterLink, StatusPillComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  template: `
    <fieldset
      class="m-0 grid min-w-0 gap-(--eg-space-3) border-0 p-0"
      data-testid="onboarding-work-source"
      [attr.aria-busy]="connections.isLoading()"
    >
      <legend class="mb-(--eg-space-3) p-0 text-sm font-semibold">{{ legend }}</legend>
      @for (option of options; track option.value) {
        <label
          class="flex min-h-(--eg-control-touch) min-w-0 cursor-pointer items-start gap-(--eg-space-4) rounded-(--eg-radius-md) border border-(--eg-border-control) p-(--eg-space-4) has-checked:border-primary has-checked:bg-(--eg-accent-soft)"
        >
          <input
            type="radio"
            class="mt-(--eg-space-1) shrink-0 accent-(--eg-accent) focus-visible:outline-solid focus-visible:outline-(length:--eg-focus-width) focus-visible:outline-ring focus-visible:outline-offset-(--eg-focus-offset)"
            [name]="'onboarding-work-source'"
            [value]="option.value"
            [checked]="selected() === option.value"
            [attr.data-testid]="'onboarding-source-' + option.value"
            [attr.aria-labelledby]="'onboarding-source-name-' + option.value"
            [attr.aria-describedby]="'onboarding-source-hint-' + option.value"
            (change)="choice.set(option.value)"
          />
          <span class="grid min-w-0 gap-(--eg-space-1)">
            <span class="flex min-w-0 flex-wrap items-center gap-(--eg-space-3)">
              <span class="font-semibold" [id]="'onboarding-source-name-' + option.value">{{
                option.name
              }}</span>
              @if (stateOf(option.value); as state) {
                <app-status-pill
                  [attr.data-source-state]="state"
                  [tone]="state === 'active' ? 'success' : 'warning'"
                  [label]="state === 'active' ? connectedLabel : reauthLabel"
                />
              }
            </span>
            <span
              class="text-sm text-muted-foreground"
              [id]="'onboarding-source-hint-' + option.value"
              >{{ option.hint }}</span
            >
          </span>
        </label>
      }
    </fieldset>
    <p
      class="m-0 text-sm text-muted-foreground"
      role="status"
      data-testid="onboarding-source-loading"
      [class.sr-only]="!connections.isLoading()"
    >
      @if (connections.isLoading()) {
        {{ loadingLabel }}
      }
    </p>
    @if (connections.error()) {
      <app-inline-feedback
        data-testid="onboarding-source-error"
        [tone]="'warning'"
        [title]="forbidden() ? forbiddenLabel : failedLabel"
        [announcement]="'polite'"
      >
        @if (!forbidden()) {
          <button
            hlmBtn
            feedbackAction
            type="button"
            [variant]="'outline'"
            [size]="'sm'"
            class="h-auto max-w-full justify-self-start whitespace-normal"
            data-testid="onboarding-source-retry"
            (click)="connections.reload()"
          >
            {{ retryLabel }}
          </button>
        }
      </app-inline-feedback>
    }
    @if (action(); as action) {
      <div class="grid min-w-0 justify-items-start gap-(--eg-space-3)">
        <p class="m-0 text-sm text-muted-foreground" id="onboarding-source-action-hint">
          {{ integrationsHint }}
        </p>
        <a
          hlmBtn
          [variant]="'outline'"
          class="h-auto max-w-full whitespace-normal"
          data-testid="onboarding-source-link"
          [attr.aria-describedby]="'onboarding-source-action-hint'"
          [routerLink]="trackersLink()"
          >{{ action }}</a
        >
      </div>
    }
    <section
      class="grid min-w-0 gap-(--eg-space-3) border-t border-border pt-(--eg-space-5)"
      aria-labelledby="onboarding-ci-title"
    >
      <h3 class="m-0 min-w-0 text-base font-semibold" id="onboarding-ci-title">
        <button
          hlmBtn
          type="button"
          [variant]="'outline'"
          class="h-auto min-h-(--eg-control-touch) w-full justify-between gap-(--eg-space-3) whitespace-normal text-start"
          data-testid="onboarding-ci-toggle"
          [attr.aria-controls]="'onboarding-ci-panel'"
          [attr.aria-describedby]="'onboarding-ci-hint'"
          [attr.aria-expanded]="ciOpen()"
          (click)="ciOpen.set(!ciOpen())"
        >
          {{ ciTitle }}
          <hlm-icon name="lucideChevronDown" class="shrink-0" [class.rotate-180]="ciOpen()" />
        </button>
      </h3>
      <p class="m-0 text-sm text-muted-foreground" id="onboarding-ci-hint">{{ ciHint }}</p>
      <div id="onboarding-ci-panel" class="min-w-0" [hidden]="!ciOpen()">
        <ng-content />
      </div>
    </section>
  `,
})
export class TrackerStepComponent {
  private readonly data = inject(TrackerDataService);
  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();
  readonly active = input(true);

  /** Read each time the step is viewed, so a connection made elsewhere shows on return. */
  protected readonly connections = resource({
    params: () => (this.active() ? this.projectId() : undefined),
    loader: ({ params, abortSignal }) => this.data.listConnections(params, abortSignal),
  });
  private readonly live = computed(() =>
    this.connections.hasValue()
      ? this.connections.value().items.filter((connection) => connection.state !== 'disconnected')
      : [],
  );
  private readonly connectedSource = computed<WorkSource>(() => {
    const live = this.live();
    return (
      (live.find((connection) => connection.state === 'active') ?? live[0])?.provider ?? 'documents'
    );
  });
  /** What the visitor picked for this project; a read that ends later does not replace it. */
  protected readonly choice = linkedSignal<string, WorkSource | null>({
    source: this.projectId,
    computation: () => null,
  });
  protected readonly selected = computed(() => this.choice() ?? this.connectedSource());
  /** A refusal that asking again cannot change. */
  protected readonly forbidden = computed(
    () => trackerRefusalOf(this.connections.error())?.kind === 'forbidden',
  );
  /** Read by the parent: the CI panel's content reads and reveals nothing while collapsed. */
  readonly ciOpen = linkedSignal({ source: this.projectId, computation: () => false });
  protected readonly trackersLink = computed(() => [
    '/orgs',
    this.orgId(),
    'projects',
    this.projectId(),
    'trackers',
  ]);
  protected readonly action = computed(() => {
    const source = this.selected();
    if (source === 'documents' || this.forbidden()) return null;
    const name = PROVIDER_NAMES[source];
    const state = this.stateOf(source);
    if (state === 'active') {
      return $localize`:@@onboarding.source.manage:Open Integrations`;
    }
    return state === 'needs_reauth'
      ? $localize`:@@onboarding.source.reconnect:Reconnect ${name}:provider:`
      : $localize`:@@onboarding.source.connect:Connect ${name}:provider:`;
  });

  protected readonly legend = $localize`:@@onboarding.source.legend:Where does your work come from?`;
  protected readonly options: readonly {
    readonly value: WorkSource;
    readonly name: string;
    readonly hint: string;
  }[] = [
    {
      value: 'jira_cloud',
      name: PROVIDER_NAMES.jira_cloud,
      hint: $localize`:@@onboarding.source.jira-hint:Import epics, stories and bugs from Jira Cloud. Read access only.`,
    },
    {
      value: 'linear',
      name: PROVIDER_NAMES.linear,
      hint: $localize`:@@onboarding.source.linear-hint:Import projects and issues from Linear. Read access only.`,
    },
    {
      value: 'documents',
      name: $localize`:@@onboarding.source.documents:Documents only`,
      hint: $localize`:@@onboarding.source.documents-hint:Add requirements and test cases in Evidgate. Nothing is connected.`,
    },
  ];
  protected readonly connectedLabel = $localize`:@@onboarding.source.connected:Connected`;
  protected readonly reauthLabel = $localize`:@@onboarding.source.reauth:Reconnect needed`;
  protected readonly loadingLabel = $localize`:@@onboarding.source.loading:Checking tracker connections…`;
  protected readonly failedLabel = $localize`:@@onboarding.source.failed:Tracker connections could not be checked. You can still continue.`;
  protected readonly forbiddenLabel = $localize`:@@onboarding.source.forbidden:You do not have access to tracker connections for this project. You can still continue with documents only.`;
  protected readonly retryLabel = $localize`:@@onboarding.source.retry:Check again`;
  protected readonly integrationsHint = $localize`:@@onboarding.source.integrations-hint:Connections are managed on the Integrations page. This step is optional.`;
  protected readonly ciTitle = $localize`:@@onboarding.source.ci-title:Send results from your CI`;
  protected readonly ciHint = $localize`:@@onboarding.source.ci-hint:Optional. Create an ingest token to upload test results. You can skip this and do it later.`;

  protected stateOf(source: WorkSource): 'active' | 'needs_reauth' | null {
    const states = this.live().filter((connection) => connection.provider === source);
    if (states.some((connection) => connection.state === 'active')) return 'active';
    return states.length > 0 ? 'needs_reauth' : null;
  }
}
