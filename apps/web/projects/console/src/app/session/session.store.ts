// What this tab knows about its staff session. The server decides; this only remembers the last
// answer, and holds nothing that outlives the tab.

import { DestroyRef, inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { rfc3339InstantMs } from '@web/shared/time/rfc3339-instant';

import type { OperatorSession } from '../api/operator-wire';

export type SessionState =
  | { readonly status: 'unknown' }
  | { readonly status: 'signed-in'; readonly session: OperatorSession }
  | {
      readonly status: 'signed-out';
      /** `expired`: the server refused a session this tab had. */
      readonly cause: 'none' | 'signed-out' | 'expired';
    };

const INITIAL: { readonly state: SessionState } = { state: { status: 'unknown' } };

/** Tabs share one session but each keeps its own idle deadline; a message carries no data. */
const ACTIVITY_CHANNEL = 'evidgate-console-activity';

export const SessionStore = signalStore(
  { providedIn: 'root' },
  withState(INITIAL),
  withMethods((store) => {
    /** The console route a signed-out visitor asked for; kept in memory only. */
    let askedRoute: string | null = null;
    /** How far the server's clock runs ahead of this one, so a wrong clock ends no session. */
    let ahead = 0;
    /** How long after a call the server lets the session idle. */
    let idleWindow = 0;

    /** Moves the idle deadline for a call the server accepted; false when nothing moved. */
    const extend = (): boolean => {
      const state = store.state();
      if (state.status !== 'signed-in') return false;
      const { session } = state;
      const idle = rfc3339InstantMs(session.idleExpiresAt);
      const absolute = rfc3339InstantMs(session.absoluteExpiresAt);
      if (idle === null || absolute === null) return false;
      // The server never lets the idle deadline pass the absolute one.
      const moved = Math.min(Date.now() + ahead + idleWindow, absolute);
      // Below a second the two readings are the same deadline, not a new one.
      if (moved - idle < 1000) return false;
      const idleExpiresAt = new Date(moved).toISOString();
      patchState(store, {
        state: { status: 'signed-in', session: { ...session, idleExpiresAt } },
      });
      return true;
    };

    const tabs =
      typeof BroadcastChannel === 'function' ? new BroadcastChannel(ACTIVITY_CHANNEL) : null;
    if (tabs) {
      tabs.onmessage = () => void extend();
      inject(DestroyRef).onDestroy(() => tabs.close());
    }

    return {
      signedIn(session: OperatorSession, serverNow: number = Date.now()): void {
        ahead = serverNow - Date.now();
        idleWindow = (rfc3339InstantMs(session.idleExpiresAt) ?? serverNow) - serverNow;
        patchState(store, { state: { status: 'signed-in', session } });
      },
      /** An accepted call moved the server's idle deadline, for this tab and the others. */
      active(): void {
        if (extend()) tabs?.postMessage(null);
      },
      /** Milliseconds left until a server deadline; zero for one that cannot be read. */
      msUntil(deadline: string): number {
        const at = rfc3339InstantMs(deadline);
        return at === null ? 0 : at - (Date.now() + ahead);
      },
      signedOut(): void {
        askedRoute = null;
        patchState(store, { state: { status: 'signed-out', cause: 'signed-out' } });
      },
      lost(): void {
        const state = store.state();
        if (state.status === 'signed-out') return;
        const cause = state.status === 'signed-in' ? 'expired' : 'none';
        patchState(store, { state: { status: 'signed-out', cause } });
      },
      remember(route: string): void {
        askedRoute = route;
      },
      asked(): string | null {
        return askedRoute;
      },
    };
  }),
);

export type SessionStore = InstanceType<typeof SessionStore>;
