// The frame around every protected screen. It owns what happens when the session ends: the screen is
// removed at once, so drafts and server data go with it, and the sign-in page takes over.

import { DOCUMENT, formatDate, NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  type ElementRef,
  inject,
  LOCALE_ID,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { isApiRequestError } from '@web/core/http/api-error';
import { targetBundlePath } from '@web/shared/i18n/locale-bundle-path';
import { ThemeService } from '@web/shared/theme/theme.service';
import { shortDateFormat } from '@web/shared/time/short-date-format';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { OperatorApi } from '../api/operator-api';
import { SessionDeadline } from '../session/session-deadline';
import { SignInAgainComponent } from '../session/sign-in-again.component';
import { SessionStore } from '../session/session.store';
import { ExpiringDialogComponent } from './expiring-dialog.component';
import { NAV_ENTRIES } from './nav';
import { shortOrgId, SupportAccess } from './support-access';

@Component({
  selector: 'ops-shell',
  imports: [
    ExpiringDialogComponent,
    HlmButton,
    NgTemplateOutlet,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
    SignInAgainComponent,
  ],
  providers: [SessionDeadline],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './shell.component.html',
})
export class ShellComponent {
  private readonly api = inject(OperatorApi);
  private readonly session = inject(SessionStore);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  protected readonly theme = inject(ThemeService);
  protected readonly deadline = inject(SessionDeadline);
  private readonly locale = inject(LOCALE_ID);
  private readonly support = inject(SupportAccess);
  private readonly menu = viewChild.required<ElementRef<HTMLDetailsElement>>('menu');
  protected readonly nav = NAV_ENTRIES;
  /** `unverified`: the request token was refused, which only a new sign-in replaces. */
  protected readonly signOutFailure = signal<'unconfirmed' | 'unverified' | null>(null);
  protected readonly stayFailed = signal(false);
  protected readonly leaving = signal(false);

  protected readonly ended = computed(() => this.session.state().status === 'signed-out');
  protected readonly account = computed(() => {
    const state = this.session.state();
    if (state.status !== 'signed-in') return null;
    const { displayId, idleExpiresAt, absoluteExpiresAt } = state.session;
    return {
      id: escapeFormatChars(displayId),
      idle: this.clock(idleExpiresAt),
      end: this.clock(absoluteExpiresAt),
    };
  });

  /** Drawn only while a screen shows one organization's data. */
  protected readonly access = computed(() => {
    const shown = this.support.organization();
    if (shown === null) return null;
    const format = shortDateFormat(this.locale, true, 'medium');
    const until = formatDate(shown.expiresAt, format, this.locale, 'UTC');
    return $localize`:@@console.shell.support-access:Support access: organization ${shortOrgId(shown.orgId)}:org: until ${until}:until: UTC`;
  });

  /** The same screen in the other language bundle; `null` outside a localized build. */
  protected readonly language = computed(() => {
    this.router.lastSuccessfulNavigation();
    const target = this.locale.startsWith('vi') ? 'en' : 'vi';
    const href = targetBundlePath(this.document.baseURI, target, this.router.url);
    return href === null
      ? null
      : { href, target, label: target === 'vi' ? 'Tiếng Việt' : 'English' };
  });

  protected readonly stayPut = (): void => undefined;
  protected readonly closeMenu = (): void => {
    this.menu().nativeElement.open = false;
  };

  constructor() {
    effect(() => {
      const state = this.session.state();
      if (state.status !== 'signed-out') return;
      untracked(() => {
        // Signing out on purpose forgets the screen; an ended session returns to it.
        if (state.cause !== 'signed-out') this.session.remember(this.router.url);
        void this.router.navigateByUrl('/sign-in');
      });
    });
  }

  protected skip(event: Event): void {
    event.preventDefault();
    this.document.getElementById('content')?.focus();
  }

  protected async signOut(): Promise<void> {
    if (this.leaving()) return;
    this.leaving.set(true);
    this.signOutFailure.set(null);
    try {
      await this.api.signOut();
    } catch (failure) {
      if (!isApiRequestError(failure)) throw failure;
      this.signOutFailure.set(failure.error.kind === 'csrf_failed' ? 'unverified' : 'unconfirmed');
      this.deadline.dismiss();
    } finally {
      this.leaving.set(false);
    }
  }

  protected async stay(): Promise<void> {
    this.stayFailed.set(false);
    try {
      await this.api.readSession();
      this.deadline.dismiss();
    } catch (failure) {
      if (!isApiRequestError(failure)) throw failure;
      this.stayFailed.set(true);
    }
  }

  private clock(instant: string): { readonly raw: string; readonly time: string } {
    return { raw: instant, time: `${formatDate(instant, 'HH:mm', this.locale, 'UTC')} UTC` };
  }
}
