// The two signed-out links that carry a bearer secret in the URL fragment: the e-mailed sign-in link
// (`/sign-in/magic#t=<token>`) and the invite landing (`/invite#invite_token=<token>`). A fragment is
// never sent to a server and never reaches Angular's router, so reading and stripping it here, before
// bootstrap, keeps the token out of the URL, the Referer, history and logs. It lives in memory, with
// one exception: the language switch on a link page loads the other locale bundle and carries a
// still-usable token there in the URL fragment.

import { InjectionToken, signal, type Signal } from '@angular/core';

export type LinkKind = 'magic' | 'invite';

/**
 * What the fragment of a link page held when it arrived. `token` is `null` when a fragment was
 * present but was not a well-formed token for this kind of link: the page shows "no link" then.
 */
export interface ArrivedLink {
  readonly kind: LinkKind;
  readonly token: string | null;
}

const MAGIC_PATH = /(?:^|\/)(?:(?:vi|en)\/)?sign-in\/magic\/?$/;
const INVITE_PATH = /(?:^|\/)(?:(?:vi|en)\/)?invite\/?$/;
const MAGIC_HASH = /^#t=([A-Za-z0-9_-]{1,512})$/;
const INVITE_HASH = /^#invite_token=([A-Za-z0-9_-]{1,512})$/;

/** The one in-memory holder; the router binder hands each page the same instance. */
export class LinkSecretStore {
  private readonly stored = signal<ArrivedLink | null>(null);

  /** The link that arrived on this page, until its page takes it. */
  readonly arrived: Signal<ArrivedLink | null> = this.stored.asReadonly();

  /**
   * Returns and forgets the arrival of `kind`. A page takes only its own kind: an arrival of the
   * other kind is left alone so that page can still take it.
   */
  take(kind: LinkKind): ArrivedLink | null {
    const current = this.stored();
    if (current === null || current.kind !== kind) {
      return null;
    }
    this.stored.set(null);
    return current;
  }

  /**
   * Reads the current location once. On a link path the fragment is removed with `replaceState`
   * (the path, query and existing history state stay) and the parsed arrival is stored; a fragment
   * that is not this link's well-formed token leaves `token: null`. Any other path is untouched.
   */
  capture(view: Window): void {
    const { pathname, search, hash } = view.location;
    const kind: LinkKind | null = MAGIC_PATH.test(pathname)
      ? 'magic'
      : INVITE_PATH.test(pathname)
        ? 'invite'
        : null;
    if (kind === null) {
      return;
    }
    if (hash === '') {
      return;
    }

    const match = (kind === 'magic' ? MAGIC_HASH : INVITE_HASH).exec(hash);
    view.history.replaceState(view.history.state, '', pathname + search);
    this.stored.set({ kind, token: match?.[1] ?? null });
  }
}

const theStore = new LinkSecretStore();

/** The app-wide arrival store; the root factory always answers the instance `watchLinkSecrets` fills. */
export const LINK_SECRETS = new InjectionToken<LinkSecretStore>('LINK_SECRETS', {
  providedIn: 'root',
  factory: () => theStore,
});

/**
 * Captures the link now — before Angular bootstraps, so its router never sees the fragment — and
 * again whenever the browser navigates (`popstate`, `hashchange`).
 */
export function watchLinkSecrets(view: Window): void {
  theStore.capture(view);
  const recapture = (): void => theStore.capture(view);
  view.addEventListener('popstate', recapture);
  view.addEventListener('hashchange', recapture);
}
