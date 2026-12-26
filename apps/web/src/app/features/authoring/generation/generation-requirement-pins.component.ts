// The requirement versions a run was made from, as the server recorded them. The run keeps ids and
// version numbers only, so titles are read now and shown beside the recorded version.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  resource,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { GenerationRequirementPinDto } from '@evidgate/sdk';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { GenerationFlowStore } from './generation-flow.store';
import { readRequirementHead } from './generation-requirements.feature';

/** Title reads in flight at once; a run names at most twenty requirements. */
const READS_AT_ONCE = 5;

@Component({
  selector: 'app-generation-requirement-pins',
  imports: [RouterLink, RequestStateComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <h4
      id="generation-pins-title"
      class="m-0 text-sm font-semibold"
      i18n="@@authoring.generation.pins-title"
    >
      Made from these requirements
    </h4>
    <ul
      class="m-0 grid min-w-0 list-none gap-(--eg-space-2) p-0"
      aria-labelledby="generation-pins-title"
    >
      @for (row of rows(); track row.pin.requirement_id) {
        <li
          class="min-w-0 text-sm wrap-anywhere"
          [attr.data-requirement-pin]="row.pin.requirement_id"
        >
          @switch (row.state) {
            @case ('ready') {
              <a
                class="inline-flex min-h-(--eg-control-touch) items-center text-primary underline"
                [routerLink]="['../authoring/requirements', row.pin.requirement_id]"
              >
                <bdi>{{ row.title }}</bdi>
              </a>
            }
            @case ('loading') {
              <span i18n="@@authoring.generation.pins-loading">Loading the title…</span>
            }
            @case ('missing') {
              <span i18n="@@authoring.generation.pins-missing">
                This requirement is no longer available
              </span>
            }
            @default {
              <span i18n="@@authoring.generation.pins-unread">Title not available</span>
            }
          }
          <span class="text-muted-foreground">
            —
            <ng-container i18n="@@authoring.generation.requirement-version">
              Version {{ row.pin.version_no }}
            </ng-container>
          </span>
        </li>
      }
    </ul>
    @if (failure(); as refused) {
      <app-request-state
        [status]="'error'"
        [error]="refused"
        [retryEligible]="true"
        [retryBusy]="titles.isLoading()"
        (retry)="titles.reload()"
      />
    }
  `,
})
export class GenerationRequirementPinsComponent {
  private readonly data = inject(RequirementsDataService);
  private readonly session = inject(SessionStore);
  private readonly flow = inject(GenerationFlowStore);

  readonly pins = input.required<readonly GenerationRequirementPinDto[]>();

  /** A string, so a poll that answers the same pins reads nothing again. */
  private readonly ids = computed(() =>
    this.pins()
      .map((pin) => pin.requirement_id)
      .join(','),
  );
  private readonly source = computed(() => {
    const project = this.flow.projectId();
    const ids = this.ids();
    return project !== null && this.session.has('authoring:read') ? { project, ids } : undefined;
  });
  protected readonly titles = resource({
    params: () => this.source(),
    loader: async ({ params, abortSignal }) => {
      const ids = params.ids.split(',');
      const titles = new Map<string, string | null>();
      for (let start = 0; start < ids.length; start += READS_AT_ONCE) {
        await Promise.all(
          ids.slice(start, start + READS_AT_ONCE).map(async (id) => {
            const head = await readRequirementHead(this.data, params.project, id, abortSignal);
            titles.set(id, head?.title ?? null);
          }),
        );
      }
      return titles;
    },
  });
  protected readonly failure = computed<ApiError | null>(() => {
    const error = this.titles.error();
    return isApiRequestError(error) ? error.error : null;
  });
  protected readonly rows = computed(() => {
    const read = this.titles.hasValue() ? this.titles.value() : null;
    const failed = this.titles.error() !== undefined || this.source() === undefined;
    return this.pins().map((pin) => {
      const title = read?.get(pin.requirement_id);
      const state =
        title === undefined
          ? failed
            ? ('unread' as const)
            : ('loading' as const)
          : title === null
            ? ('missing' as const)
            : ('ready' as const);
      return { pin, state, title: title ?? '' };
    });
  });
}
