import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { RoleProfile } from '@evidgate/sdk';
import { HlmBadge } from '@evidgate/ui/badge';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { kindLabel, languageLabel } from './role-profiles.model';

/** Where one stored version came from and who saved it. */
@Component({
  selector: 'app-role-profile-provenance',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AbsoluteTimeComponent, CopyableIdentifierComponent, HlmBadge],
  host: { class: 'block min-w-0' },
  template: `
    @let version = profile();
    <dl
      class="hlm-field-grid m-0 wrap-anywhere [&_dd]:m-0 [&_dd]:min-w-0 [&_dt]:text-sm [&_dt]:text-muted-foreground"
    >
      <div [attr.data-role-meta]="'version'">
        <dt i18n="@@authoring.role-profiles.column-version">Version</dt>
        <dd class="tabular-nums">{{ version.version_no }}</dd>
      </div>
      <div [attr.data-role-meta]="'status'">
        <dt i18n="@@authoring.role-profiles.column-status">Status</dt>
        <dd>
          <span hlmBadge [variant]="version.retired ? 'secondary' : 'outline'">
            @if (version.retired) {
              <ng-container i18n="@@authoring.role-profiles.retired">Retired</ng-container>
            } @else {
              <ng-container i18n="@@authoring.role-profiles.active">Active</ng-container>
            }
          </span>
        </dd>
      </div>
      <div [attr.data-role-meta]="'origin'">
        <dt i18n="@@authoring.role-profiles.origin">Origin</dt>
        <dd>
          @if (version.seed; as seed) {
            <span i18n="@@authoring.role-profiles.cloned-from">Cloned from platform template</span
            >&ngsp;<bdi>{{ escape(seed.code) }}</bdi
            >&ngsp;{{ '· v' + seed.version + ' · ' + origin() }}
          } @else {
            <span i18n="@@authoring.role-profiles.from-scratch">Created from scratch</span>
          }
        </dd>
      </div>
      <div [attr.data-role-meta]="'saved-at'">
        <dt i18n="@@authoring.role-profiles.saved-at">Saved at (UTC)</dt>
        <dd><app-absolute-time [value]="version.created_at" /></dd>
      </div>
      <div [attr.data-role-meta]="'author'">
        <dt>{{ authorLabel }}</dt>
        <dd>
          <app-copyable-identifier [value]="version.author_membership_id" [label]="authorLabel" />
        </dd>
      </div>
      <div [attr.data-role-meta]="'hash'">
        <dt>{{ hashLabel }}</dt>
        <dd><app-copyable-identifier [value]="version.content_hash" [label]="hashLabel" /></dd>
      </div>
      <div class="hlm-field-wide" [attr.data-role-meta]="'reason'">
        <dt i18n="@@authoring.role-profiles.reason-column">Reason</dt>
        <dd class="whitespace-pre-wrap">
          @if (version.reason) {
            <bdi>{{ version.reason }}</bdi>
          } @else {
            <span i18n="@@authoring.role-profiles.not-set">Not set</span>
          }
        </dd>
      </div>
    </dl>
  `,
})
export class RoleProfileProvenanceComponent {
  readonly profile = input.required<RoleProfile>();
  protected readonly escape = escapeFormatChars;
  protected readonly authorLabel = $localize`:@@authoring.role-profiles.author:Author membership`;
  protected readonly hashLabel = $localize`:@@authoring.role-profiles.hash:Content hash`;
  protected readonly origin = computed(() => {
    const seed = this.profile().seed;
    return seed ? `${kindLabel(seed.output_kind)} · ${languageLabel(seed.locale)}` : '';
  });
}
