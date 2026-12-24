// Send the fixed test message and follow it to a result. Accepted by the provider is the most this
// screen can say: it never says delivered and never shows who the message went to.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  input,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { SignInAgainComponent } from '../session/sign-in-again.component';
import type { SettingsStore } from '../settings/settings.store';
import { BannerComponent, type BannerTone } from '../ui/banner.component';
import { MailTestStore } from './mail-test.store';
import type { MailTest } from './mail-wire';

interface Outcome {
  readonly tone: BannerTone;
  readonly heading: string;
  readonly body: string;
  /** The server's failure code, shown as an identifier. */
  readonly code: string | null;
}

@Component({
  selector: 'ops-mail-test',
  imports: [
    BannerComponent,
    HlmButton,
    HlmCardImports,
    ReauthDialogComponent,
    SignInAgainComponent,
  ],
  providers: [MailTestStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './mail-test.component.html',
})
export class MailTestComponent {
  private readonly injector = inject(Injector);
  protected readonly store = inject(MailTestStore);
  /** The mail settings on screen: the message is sent under their revision. */
  readonly mail = input.required<SettingsStore>();
  private readonly trigger = viewChild.required<ElementRef<HTMLButtonElement>>('trigger');
  private readonly result = viewChild('result', { read: BannerComponent });

  protected readonly configured = computed(
    () => this.mail().current()?.view.secrets['api_key']?.configured === true,
  );
  protected readonly unavailable = computed(
    () => !this.configured() || this.store.busy() || this.store.waiting(),
  );
  protected readonly outdated = computed(() => {
    const test = this.store.test();
    return test !== null && test.revisionId !== this.mail().current()?.view.revision.id;
  });
  protected readonly outcome = computed(() => {
    const test = this.store.test();
    return test === null ? null : outcomeOf(test, this.store.stopped());
  });

  protected async send(): Promise<void> {
    const etag = this.mail().current()?.etag;
    if (this.unavailable() || etag === undefined) return;
    await this.store.send(etag, () => this.mail().reread());
  }

  protected async check(): Promise<void> {
    await this.store.check();
    // The button leaves with the queued state; focus goes to what replaced it.
    if (this.store.test()?.state !== 'queued') {
      afterNextRender(() => this.result()?.focusHeading(), { injector: this.injector });
    }
  }

  protected closeReauth(): void {
    this.store.closeReauth();
    afterNextRender(() => this.trigger().nativeElement.focus(), { injector: this.injector });
  }
}

function outcomeOf(test: MailTest, stopped: boolean): Outcome {
  const code = test.failureCode === null ? null : escapeFormatChars(test.failureCode);
  switch (test.state) {
    case 'queued':
      return {
        tone: 'info',
        heading: $localize`:@@console.mail-test.queued-title:Queued`,
        body: stopped
          ? $localize`:@@console.mail-test.queued-stopped:There is no result yet, and this screen stopped checking by itself.`
          : $localize`:@@console.mail-test.queued:The request is in the queue. There is no result yet. This screen checks again every few seconds.`,
        code,
      };
    case 'provider_accepted':
      return {
        tone: 'success',
        heading: $localize`:@@console.mail-test.accepted-title:Accepted by the provider`,
        body: $localize`:@@console.mail-test.accepted:Accepted does not mean delivered to the mailbox.`,
        code,
      };
    case 'failed':
      return {
        tone: 'destructive',
        heading: $localize`:@@console.mail-test.failed-title:The test message failed`,
        body: failureText(test.failureCode),
        code,
      };
    case 'suppressed':
      return {
        tone: 'warning',
        heading: $localize`:@@console.mail-test.suppressed-title:The test message was suppressed`,
        body: failureText(test.failureCode),
        code,
      };
  }
}

function failureText(code: string | null): string {
  switch (code) {
    case 'mail_disabled':
      return $localize`:@@console.mail-test.code-disabled:Outgoing mail was turned off before the message could be sent.`;
    case 'diagnostic_recipient_missing':
      return $localize`:@@console.mail-test.code-recipient:The deployment has no test recipient configured.`;
    case 'configuration_changed':
      return $localize`:@@console.mail-test.code-changed:The mail settings changed before the message was sent. Send the test again.`;
    case 'suppression_unavailable':
      return $localize`:@@console.mail-test.code-suppression:The suppression list could not be read, so the message was not sent.`;
    case 'address_suppressed':
      return $localize`:@@console.mail-test.code-suppressed:The test recipient is on the suppression list, so the message was not sent.`;
    case 'attempts_exhausted':
      return $localize`:@@console.mail-test.code-exhausted:Every attempt failed and the server stopped trying.`;
    case 'send_error':
      return $localize`:@@console.mail-test.code-send:Sending the message failed.`;
    case 'provider_unavailable':
      return $localize`:@@console.mail-test.code-unreachable:The mail provider could not be reached.`;
    case 'provider_refused':
      return $localize`:@@console.mail-test.code-refused:The mail provider refused the message.`;
    default:
      return $localize`:@@console.mail-test.code-other:The message was not sent. The server gave a reason this screen does not know.`;
  }
}
