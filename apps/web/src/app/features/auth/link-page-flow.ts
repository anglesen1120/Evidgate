// What the two mailed-link pages share: hold the token in memory, find out who is signed in, post the
// token once per press, sign out on request and carry the link into the other language bundle.
// Nothing is posted on load: a link is consumed only by a press.

import { DOCUMENT } from '@angular/common';
import { computed, DestroyRef, effect, inject, LOCALE_ID, signal, untracked } from '@angular/core';
import { Router } from '@angular/router';

import { IdentityDataService } from '../../core/data/identity-data.service';
import { MailSignInDataService } from '../../core/data/mail-sign-in-data.service';
import { isApiRequestError, type ApiError } from '../../core/http/api-error';
import { createIntentRunner } from '../../core/http/retry';
import { SessionStore } from '../../core/session/session.store';
import { localeBundlePath } from '../../shared/i18n/locale-bundle-path';
import { LOCATION_REPLACE } from './auth-flow';
import { LINK_SECRETS, type ArrivedLink, type LinkKind } from './link-secret';

const LINK_ADDRESS: Readonly<Record<LinkKind, { route: string; fragment: string }>> = {
  magic: { route: '/sign-in/magic', fragment: 't' },
  invite: { route: '/invite', fragment: 'invite_token' },
};

export type LinkStage<Refusal extends string = never> =
  | 'checking'
  /** The session could not be read, so it is unknown whether the link may be used. */
  | 'unchecked'
  | 'signed-in'
  | 'signing-out'
  | 'none'
  | 'malformed'
  | 'ready'
  | 'sending'
  | 'rate-limited'
  | 'unavailable'
  | 'failed'
  | 'accepted'
  | Refusal;

const BUSY: readonly string[] = ['checking', 'signing-out', 'sending', 'accepted'];
const SENDABLE: readonly string[] = ['ready', 'rate-limited', 'unavailable', 'failed'];

export interface LinkPageOptions<Refusal extends string> {
  readonly kind: LinkKind;
  /** Posts the token; rejects with `ApiRequestError` on a refusal. */
  readonly send: (token: string) => Promise<void>;
  /** The terminal refusal an answer stands for, or `null` when trying again can help. */
  readonly refusal: (error: ApiError) => Refusal | null;
  /** Where an accepted link leads. */
  readonly accepted: () => void;
}

/** Construct in an injection context; the token lives in this object's memory and nowhere else. */
export class LinkPageFlow<Refusal extends string = never> {
  private readonly secrets = inject(LINK_SECRETS);
  private readonly session = inject(SessionStore);
  private readonly identity = inject(IdentityDataService);
  private readonly mail = inject(MailSignInDataService);
  private readonly router = inject(Router);
  private readonly replace = inject(LOCATION_REPLACE);
  private readonly baseURI = inject(DOCUMENT).baseURI;
  private readonly locale = inject(LOCALE_ID);
  private readonly abort = new AbortController();
  private readonly runner = createIntentRunner(() => this.options.send(this.token ?? ''));
  private readonly state = signal<LinkStage<Refusal>>('checking');
  private readonly address = signal<string | null>(null);
  private readonly refusedSignOut = signal(false);
  private token: string | null = null;
  /** Counts arrivals, so an answer for an earlier link is dropped. */
  private generation = 0;

  readonly stage = this.state.asReadonly();
  /** The signed-in address; `null` when it could not be read. */
  readonly email = this.address.asReadonly();
  readonly signOutFailed = this.refusedSignOut.asReadonly();
  /** A request is in flight or the page is leaving: the language switch waits. */
  readonly busy = computed(() => BUSY.includes(this.state()));
  readonly retryAfterSeconds = this.runner.retryAfterSeconds;
  readonly retryEligible = this.runner.retryEligible;

  constructor(private readonly options: LinkPageOptions<Refusal>) {
    this.accept(this.secrets.take(options.kind));
    // A second link pasted into the same tab replaces this one.
    effect(() => {
      if (this.secrets.arrived()?.kind === options.kind) {
        untracked(() => this.accept(this.secrets.take(options.kind)));
      }
    });
    inject(DestroyRef).onDestroy(() => {
      this.generation += 1;
      this.token = null;
      this.abort.abort();
      this.runner.reset();
    });
  }

  async send(): Promise<void> {
    if (this.token === null || !SENDABLE.includes(this.state())) return;
    const mine = this.generation;
    this.state.set('sending');
    try {
      await this.runner.run();
    } finally {
      if (mine === this.generation) this.settle();
    }
  }

  async recheck(): Promise<void> {
    if (this.state() !== 'unchecked') return;
    this.state.set('checking');
    await this.resolveSession(() => this.session.reload());
  }

  async signOut(): Promise<void> {
    if (this.state() !== 'signed-in') return;
    const mine = this.generation;
    this.refusedSignOut.set(false);
    this.state.set('signing-out');
    try {
      await this.mail.endServerSession();
    } catch (error) {
      // A 401 says the session is already gone.
      if (!isApiRequestError(error) || error.error.kind !== 'unauthenticated') {
        if (mine !== this.generation) return;
        this.refusedSignOut.set(true);
        this.state.set('signed-in');
        return;
      }
    }
    // Without a fresh read the store would still say signed in.
    await this.resolveSession(() => this.session.reload());
  }

  continueToWorkspace(): void {
    void this.router.navigateByUrl('/', { replaceUrl: true });
  }

  switchLocale(): void {
    if (BUSY.includes(this.state())) return;
    const { route, fragment } = LINK_ADDRESS[this.options.kind];
    const carried = this.token === null ? '' : `#${fragment}=${this.token}`;
    const destination = localeBundlePath(this.baseURI, this.locale, `${route}${carried}`);
    if (destination !== null) this.replace(destination);
  }

  private accept(link: ArrivedLink | null): void {
    this.generation += 1;
    this.runner.reset();
    this.refusedSignOut.set(false);
    this.token = link?.token ?? null;
    if (this.token === null) {
      this.state.set(link === null ? 'none' : 'malformed');
      return;
    }
    this.state.set('checking');
    void this.resolveSession(() => this.session.bootstrap());
  }

  private async resolveSession(read: () => Promise<void>): Promise<void> {
    const mine = this.generation;
    // `reload()` rejects for an unreadable session, which `sessionState()` already says.
    await read().catch(() => undefined);
    if (mine !== this.generation || this.token === null) return;
    const session = this.session.sessionState();
    if (session !== 'authenticated') {
      // Only a confirmed anonymous session may use the link.
      this.state.set(session === 'anonymous' ? 'ready' : 'unchecked');
      return;
    }
    const profile = await this.identity.getMyProfile(this.abort.signal).catch(() => null);
    if (mine !== this.generation) return;
    this.address.set(profile?.email ?? null);
    this.state.set('signed-in');
  }

  private settle(): void {
    if (this.runner.status() === 'succeeded') {
      this.token = null;
      this.state.set('accepted');
      this.options.accepted();
      return;
    }
    const failure = this.runner.error();
    if (failure?.kind === 'rate_limited') {
      this.state.set('rate-limited');
    } else if (failure?.kind === 'unavailable') {
      this.state.set('unavailable');
    } else {
      const refusal = failure === null ? null : this.options.refusal(failure);
      if (refusal !== null) this.token = null;
      this.state.set(refusal ?? 'failed');
    }
  }
}
