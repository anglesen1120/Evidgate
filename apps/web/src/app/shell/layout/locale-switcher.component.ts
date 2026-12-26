import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { ShellIconComponent } from './shell-icon.component';

@Component({
  selector: 'app-locale-switcher',
  imports: [HlmButton, ShellIconComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `
    <button
      type="button"
      hlmBtn
      [variant]="'outline'"
      class="locale-toggle gap-(--eg-space-2)"
      [disabled]="disabled()"
      [attr.aria-label]="localeLabel"
      (click)="requestSwitch()"
    >
      <app-shell-icon [name]="'globe'" />
      <span lang="en" i18n="@@auth.login.locale-en">EN</span>
      <span aria-hidden="true"> / </span>
      <span lang="vi" i18n="@@auth.login.locale-vi">VI</span>
    </button>
  `,
})
export class LocaleSwitcherComponent {
  readonly disabled = input(false);
  readonly switchRequested = output<void>();
  readonly localeLabel = $localize`:@@auth.login.switch-language:EN / VI: Switch language between English and Vietnamese`;

  requestSwitch(): void {
    if (!this.disabled()) this.switchRequested.emit();
  }
}
