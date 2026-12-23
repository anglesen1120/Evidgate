import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { RoleProfileDocument } from '@evidgate/sdk';

import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { FIELD_LABELS, kindsLabel, languageLabel } from './role-profiles.model';

/** One stored document as plain read-only text. */
@Component({
  selector: 'app-role-profile-facts',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet],
  host: { class: 'block min-w-0' },
  template: `
    @let document = content();
    <dl
      class="m-0 grid min-w-0 gap-(--eg-space-4) wrap-anywhere [&_dd]:m-0 [&_dt]:text-sm [&_dt]:text-muted-foreground"
    >
      <div [attr.data-role-fact]="'name'">
        <dt>{{ labels.name }}</dt>
        <dd>
          <bdi>{{ escape(document.name) }}</bdi>
        </dd>
      </div>
      <div [attr.data-role-fact]="'description'">
        <dt>{{ labels.description }}</dt>
        <dd class="whitespace-pre-wrap">
          @if (document.description) {
            <bdi>{{ document.description }}</bdi>
          } @else {
            <ng-container [ngTemplateOutlet]="notSet" />
          }
        </dd>
      </div>
      <div [attr.data-role-fact]="'language'">
        <dt>{{ labels.language }}</dt>
        <dd>{{ language(document.language) }}</dd>
      </div>
      <div [attr.data-role-fact]="'allowed_output_kinds'">
        <dt>{{ labels.allowed_output_kinds }}</dt>
        <dd>{{ kinds(document.allowed_output_kinds) }}</dd>
      </div>
      <div [attr.data-role-fact]="'style_instructions'">
        <dt>{{ labels.style_instructions }}</dt>
        <dd class="whitespace-pre-wrap">
          @if (document.style_instructions) {
            <bdi>{{ document.style_instructions }}</bdi>
          } @else {
            <ng-container [ngTemplateOutlet]="notSet" />
          }
        </dd>
      </div>
    </dl>
    <ng-template #notSet><span i18n="@@authoring.role-profiles.not-set">Not set</span></ng-template>
  `,
})
export class RoleProfileFactsComponent {
  readonly content = input.required<RoleProfileDocument>();
  protected readonly labels = FIELD_LABELS;
  protected readonly escape = escapeFormatChars;
  protected readonly language = languageLabel;
  protected readonly kinds = kindsLabel;
}
