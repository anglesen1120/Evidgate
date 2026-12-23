import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import type { RolePromptTemplate } from '@evidgate/sdk';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmButton } from '@evidgate/ui/button';

import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { kindLabel, languageLabel } from './role-profiles.model';

/** The platform catalogue: every seed is read-only, and copying one is the only action. */
@Component({
  selector: 'app-role-profile-seeds',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmBadge, HlmButton],
  host: { class: 'block min-w-0' },
  template: `
    <ul
      class="m-0 grid list-none grid-cols-[repeat(auto-fill,minmax(min(20rem,100%),1fr))] gap-(--eg-space-4) p-0"
    >
      @for (seed of seeds(); track seed.id) {
        <li
          class="grid min-w-0 content-start gap-(--eg-space-3) rounded-(--eg-radius-md) border border-border p-(--eg-space-4) wrap-anywhere"
          [attr.data-role-seed]="seed.id"
          [attr.data-role-seed-code]="seed.seed_code"
          [attr.data-role-seed-kind]="seed.output_kind"
          [attr.data-role-seed-locale]="seed.locale"
        >
          <h3 class="m-0 text-base font-semibold" [id]="'role-seed-' + seed.id">
            <bdi>{{ escape(seed.profile_defaults.name) }}</bdi>
          </h3>
          <p class="m-0 flex flex-wrap gap-(--eg-space-2)">
            <span hlmBadge [variant]="'outline'">{{ kind(seed.output_kind) }}</span>
            <span hlmBadge [variant]="'outline'" [attr.lang]="seed.locale">{{
              language(seed.locale)
            }}</span>
            <span hlmBadge [variant]="'secondary'" class="tabular-nums">{{
              'v' + seed.seed_version
            }}</span>
          </p>
          @if (seed.profile_defaults.description) {
            <p class="m-0 text-sm text-muted-foreground" [attr.lang]="seed.locale">
              <bdi>{{ seed.profile_defaults.description }}</bdi>
            </p>
          }
          <details class="min-w-0 text-sm">
            <summary
              class="min-h-(--eg-space-7) cursor-pointer content-center pointer-coarse:min-h-(--eg-control-touch)"
              i18n="@@authoring.role-profiles.seed-instructions"
            >
              Instructions
            </summary>
            <p class="m-0 mt-(--eg-space-2) whitespace-pre-wrap" [attr.lang]="seed.locale">
              <bdi>{{ seed.profile_defaults.style_instructions }}</bdi>
            </p>
          </details>
          @if (!narrow()) {
            <button
              hlmBtn
              type="button"
              [variant]="'outline'"
              class="justify-self-start pointer-coarse:min-h-(--eg-control-touch)"
              data-role-seed-clone
              [id]="'role-seed-clone-' + seed.id"
              [disabled]="!canClone()"
              [attr.aria-disabled]="cloning() !== '' || null"
              [attr.aria-busy]="cloning() === seed.id"
              [attr.aria-labelledby]="'role-seed-clone-' + seed.id + ' role-seed-' + seed.id"
              [attr.aria-describedby]="canClone() ? null : deniedId()"
              (click)="clone.emit(seed)"
            >
              @if (cloning() === seed.id) {
                <span i18n="@@authoring.role-profiles.cloning">Cloning…</span>
              } @else {
                <span i18n="@@authoring.role-profiles.clone">Clone</span>
              }
            </button>
          }
        </li>
      }
    </ul>
  `,
})
export class RoleProfileSeedsComponent {
  readonly seeds = input.required<readonly RolePromptTemplate[]>();
  readonly canClone = input.required<boolean>();
  readonly narrow = input.required<boolean>();
  readonly cloning = input.required<string>();
  /** The id of the sentence that says why cloning is unavailable. */
  readonly deniedId = input.required<string>();
  readonly clone = output<RolePromptTemplate>();
  protected readonly escape = escapeFormatChars;
  protected readonly kind = kindLabel;
  protected readonly language = languageLabel;
}
