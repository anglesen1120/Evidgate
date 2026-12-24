// The bar above every signed-out screen: brand, language switcher and theme toggle. The page owns
// what a language switch carries over, so this component only asks for it.

import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  inject,
  input,
  LOCALE_ID,
  output,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmTooltip } from '@evidgate/ui/tooltip';

import { localeBundlePath } from '../../shared/i18n/locale-bundle-path';
import { ThemeService } from '../../shared/theme/theme.service';
import { LocaleSwitcherComponent } from '../../shell/layout/locale-switcher.component';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';

@Component({
  selector: 'app-auth-topbar',
  imports: [HlmButton, HlmTooltip, LocaleSwitcherComponent, ShellIconComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `
    <header
      class="login-topbar box-border flex flex-wrap items-center justify-between gap-(--eg-space-4) border-0 border-b-(length:--eg-border-width) border-solid border-border bg-card px-(--eg-space-4) py-(--eg-space-5) min-[421px]:px-(--eg-space-7)"
      aria-labelledby="login-brand"
    >
      <div
        class="login-brand flex items-center gap-(--eg-space-4) font-(family-name:--eg-font-display) text-xl font-(weight:--eg-weight-bold) tracking-tight"
      >
        <span
          class="grid size-(--eg-control-md) shrink-0 place-items-center rounded-md bg-primary text-primary-foreground"
        >
          <app-shell-icon class="size-(--eg-space-7)" [name]="'logo'" />
        </span>
        <span id="login-brand" i18n="@@shell.layout.brand">Evidgate</span>
      </div>
      <div class="login-preferences flex flex-wrap items-center gap-(--eg-space-3)">
        @if (canSwitchLocale) {
          <app-locale-switcher [disabled]="localeDisabled()" (switchRequested)="requestSwitch()" />
        }
        <button
          type="button"
          hlmBtn
          [variant]="'ghost'"
          [size]="'icon'"
          class="theme-toggle aria-pressed:bg-accent aria-pressed:text-accent-foreground"
          [attr.aria-label]="darkLabel"
          [hlmTooltip]="darkLabel"
          [attr.aria-pressed]="isDark()"
          (click)="toggleTheme()"
        >
          <app-shell-icon [name]="'moon'" />
        </button>
      </div>
    </header>
  `,
})
export class AuthTopbarComponent {
  private readonly theme = inject(ThemeService);
  private readonly baseURI = inject(DOCUMENT).baseURI;
  private readonly locale = inject(LOCALE_ID);

  readonly localeDisabled = input(false);
  readonly localeSwitch = output<void>();

  protected readonly isDark = this.theme.isDark;
  protected readonly canSwitchLocale = localeBundlePath(this.baseURI, this.locale, '/') !== null;
  protected readonly darkLabel = $localize`:@@shell.theme.dark-mode:Dark mode`;

  protected requestSwitch(): void {
    this.localeSwitch.emit();
  }

  protected toggleTheme(): void {
    this.theme.toggle();
  }
}
