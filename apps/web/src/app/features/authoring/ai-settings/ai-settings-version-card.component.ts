import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { AiSettingsView } from '@evidgate/sdk';
import { HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';

@Component({
  selector: 'app-ai-settings-version-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
  ],
  template: `
    @let view = version();
    <header hlmCardHeader class="border-b border-border">
      <h2 hlmCardTitle [size]="'subsection'" i18n="@@authoring.ai-settings.version-in-use">
        Version in use
      </h2>
    </header>
    <div hlmCardContent class="grid min-w-0 gap-(--eg-space-3)">
      <dl
        class="m-0 grid min-w-0 divide-y divide-border [&>div]:flex [&>div]:min-w-0 [&>div]:flex-wrap [&>div]:items-center [&>div]:justify-between [&>div]:gap-x-(--eg-space-4) [&>div]:py-(--eg-space-2) [&_dd]:m-0 [&_dd]:min-w-0 [&_dt]:eg-type-caption [&_dt]:text-muted-foreground"
      >
        <div>
          <dt i18n="@@authoring.ai-settings.current-version">Current version</dt>
          <dd class="font-semibold tabular-nums" data-ai-current-version>{{ view.version_no }}</dd>
        </div>
        @if (view.version_no > 0 || view.author || view.created_at) {
          <div>
            <dt>{{ authorLabel }}</dt>
            <dd>
              @if (view.author; as author) {
                <app-copyable-identifier [compact]="true" [value]="author" [label]="authorLabel" />
              } @else {
                <span i18n="@@authoring.import-export.not-supplied">Not supplied</span>
              }
            </dd>
          </div>
        }
        @if (view.created_at; as instant) {
          <div>
            <dt i18n="@@authoring.ai-settings.time">Saved at (UTC)</dt>
            <dd><app-absolute-time [value]="instant" /></dd>
          </div>
        }
      </dl>
      @if (view.version_no === 0) {
        <p class="m-0 text-muted-foreground" i18n="@@authoring.ai-settings.default">
          Using default guidance; no saved version exists yet.
        </p>
      }
      <p
        class="m-0 rounded-(--eg-radius-md) bg-muted p-(--eg-space-3) eg-type-caption text-foreground"
        i18n="@@authoring.ai-settings.provenance-note"
      >
        Generation runs record the settings version they read. Saving a new version does not change
        earlier cases.
      </p>
    </div>
  `,
})
export class AiSettingsVersionCardComponent {
  readonly version = input.required<AiSettingsView>();
  protected readonly authorLabel = $localize`:@@authoring.ai-settings.author:Author membership`;
}
