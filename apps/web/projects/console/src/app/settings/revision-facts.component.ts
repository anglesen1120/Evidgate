import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { HlmCardImports } from '@evidgate/ui/card';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '@web/shared/ui/values/copyable-identifier.component';

import type { SettingsView } from '../api/operator-wire';
import { ActorComponent } from './actor.component';

@Component({
  selector: 'ops-revision-facts',
  imports: [AbsoluteTimeComponent, ActorComponent, CopyableIdentifierComponent, HlmCardImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section hlmCard [attr.aria-labelledby]="titleId()">
      <div hlmCardHeader class="border-b border-border">
        @if (headingLevel() === 3) {
          <h3 hlmCardTitle [id]="titleId()">{{ heading }}</h3>
        } @else {
          <h2 hlmCardTitle [id]="titleId()">{{ heading }}</h2>
        }
      </div>
      <div hlmCardContent>
        <dl
          class="m-0 grid grid-cols-[minmax(8rem,1fr)_minmax(0,2fr)] gap-x-(--eg-space-5) gap-y-(--eg-space-3) text-sm max-md:grid-cols-1 max-md:gap-y-(--eg-space-1) [&>dd]:m-0 [&>dd]:font-semibold [&>dd]:min-w-0 max-md:[&>dd]:mb-(--eg-space-3) [&>dt]:text-xs [&>dt]:text-muted-foreground"
        >
          <dt i18n="@@console.revision.sequence">Sequence</dt>
          <dd>{{ view().revision.seq }}</dd>
          <dt i18n="@@console.revision.etag">Revision id (ETag)</dt>
          <dd>
            <app-copyable-identifier
              [value]="view().revision.id"
              [truncate]="false"
              [label]="etagLabel"
            />
          </dd>
          <dt i18n="@@console.revision.schema">Schema version</dt>
          <dd>{{ view().schemaVersion }}</dd>
          <dt i18n="@@console.revision.actor">Actor</dt>
          <dd><ops-actor [id]="view().revision.actorId" [labelled]="true" /></dd>
          <dt i18n="@@console.revision.request">Request id</dt>
          <dd>
            @if (view().revision.requestId; as requestId) {
              <app-copyable-identifier
                [value]="requestId"
                [truncate]="false"
                [label]="requestLabel"
              />
            } @else {
              —
            }
          </dd>
          <dt i18n="@@console.revision.time">Time</dt>
          <dd><app-absolute-time [value]="view().revision.createdAt" /></dd>
        </dl>
      </div>
    </section>
  `,
})
export class RevisionFactsComponent {
  readonly view = input.required<SettingsView>();
  /** 3 when the screen puts the card under a section heading. */
  readonly headingLevel = input<2 | 3>(2);
  protected readonly titleId = computed(() => `active-revision-title-${this.view().group}`);
  protected readonly heading = $localize`:@@console.settings.active:Active revision`;
  protected readonly etagLabel = $localize`:@@console.revision.etag:Revision id (ETag)`;
  protected readonly requestLabel = $localize`:@@console.revision.request:Request id`;
}
