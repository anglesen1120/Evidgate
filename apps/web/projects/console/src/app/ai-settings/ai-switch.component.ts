// Stop AI for the whole platform, or restore it in a mode the operator picks. Both wait for a recent
// sign-in and then for a confirmation; restore preselects nothing.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';

import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { SignInAgainComponent } from '../session/sign-in-again.component';
import { ActorComponent } from '../settings/actor.component';
import { BannerComponent } from '../ui/banner.component';
import { CommandDialogComponent } from '../ui/command-dialog.component';
import type { AiStore } from './ai.store';
import type { AiOverview, SwitchMode } from './ai-wire';

/** The server's own limit for a switch reason. */
const REASON_LIMIT = 2000;

@Component({
  selector: 'ops-ai-switch',
  imports: [
    AbsoluteTimeComponent,
    ActorComponent,
    BannerComponent,
    CommandDialogComponent,
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
    ReauthDialogComponent,
    SignInAgainComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './ai-switch.component.html',
})
export class AiSwitchComponent {
  private readonly injector = inject(Injector);
  readonly store = input.required<AiStore>();
  readonly overview = input.required<AiOverview>();
  private readonly trigger = viewChild.required<ElementRef<HTMLButtonElement>>('trigger');

  protected readonly reasonLimit = REASON_LIMIT;
  /** The server's mode names, shown as identifiers and never translated. */
  protected readonly modes = { enabled: 'enabled', shadow: 'shadow' } as const;
  protected readonly asking = signal<'stop' | 'restore' | null>(null);
  protected readonly chosen = signal<SwitchMode | null>(null);
  protected readonly reason = signal('');
  protected readonly stopped = computed(() => this.overview().systemSwitch.mode === 'disabled');

  protected readonly title = computed(() =>
    this.asking() === 'restore'
      ? $localize`:@@console.ai.restore-title:Restore AI?`
      : $localize`:@@console.ai.stop-title:Stop AI for the whole platform?`,
  );
  protected readonly body = computed(() =>
    this.asking() === 'restore'
      ? $localize`:@@console.ai.restore-body:Once restored, every organization can send new AI calls again.`
      : $localize`:@@console.ai.stop-body:No organization can send a new AI call until it is restored.`,
  );
  protected readonly confirmLabel = computed(() =>
    this.asking() === 'restore'
      ? $localize`:@@console.ai.restore-confirm:Restore AI`
      : $localize`:@@console.ai.stop-confirm:Stop AI`,
  );

  protected async ask(): Promise<void> {
    const store = this.store();
    if (store.busy() || !this.overview().permissions.canSetSwitch) return;
    const kind = this.stopped() ? 'restore' : 'stop';
    if (!(await store.confirmRecentSignIn())) return;
    this.chosen.set(null);
    this.reason.set('');
    this.asking.set(kind);
  }

  protected confirm(): void {
    const mode = this.asking() === 'stop' ? 'disabled' : this.chosen();
    if (mode === null) return;
    const reason = this.reason().trim();
    this.dismiss();
    void this.store().setMode(mode, reason);
  }

  protected dismiss(): void {
    this.asking.set(null);
    this.focusTrigger();
  }

  protected closeReauth(): void {
    this.store().closeReauth();
    this.focusTrigger();
  }

  private focusTrigger(): void {
    afterNextRender(() => this.trigger().nativeElement.focus(), { injector: this.injector });
  }
}
