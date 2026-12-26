// Where a signed storage or viewer address may take the browser. The address is a bearer
// credential: it is followed once and never kept, logged or rendered, and only if it is a web one.

import { DOCUMENT } from '@angular/common';
import { inject, InjectionToken } from '@angular/core';

export function isWebAddress(url: string | null | undefined): url is string {
  return !!url && /^https?:\/\//i.test(url);
}

/**
 * Follows a signed download URL in a new tab, so an expired link or a storage error never replaces
 * the app. False when there is no address to follow. A token so a spec records the call.
 */
export const OPEN_DOWNLOAD = new InjectionToken<(url: string) => boolean>(
  'evidgate.open-download',
  {
    providedIn: 'root',
    factory: () => {
      const document = inject(DOCUMENT);
      return (url: string): boolean => {
        if (!isWebAddress(url)) return false;
        const link = document.createElement('a');
        link.href = url;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.referrerPolicy = 'no-referrer';
        document.body.append(link);
        link.click();
        link.remove();
        return true;
      };
    },
  },
);

/** A blank tab waiting for the address it will show. */
export interface PendingTab {
  /** Moves the tab to the address; false, with the tab left blank, when it is not a web one. */
  show(url: string | null | undefined): boolean;
  close(): void;
}

/**
 * Opens the blank tab synchronously: a popup blocker allows it only while the press is being
 * handled, not after the request that names the page. Null when the browser refused it.
 */
export const OPEN_PENDING_TAB = new InjectionToken<() => PendingTab | null>(
  'evidgate.open-pending-tab',
  {
    providedIn: 'root',
    factory: () => {
      const view = inject(DOCUMENT).defaultView;
      return (): PendingTab | null => {
        // `noopener` as a window feature would hide the handle, so the opener is cut by hand.
        const tab = view?.open('', '_blank') ?? null;
        if (!tab) return null;
        tab.opener = null;
        const referrer = tab.document.createElement('meta');
        referrer.name = 'referrer';
        referrer.content = 'no-referrer';
        tab.document.head.append(referrer);
        return {
          show: (url) => {
            if (!isWebAddress(url)) return false;
            tab.location.replace(url);
            return true;
          },
          close: () => tab.close(),
        };
      };
    },
  },
);
