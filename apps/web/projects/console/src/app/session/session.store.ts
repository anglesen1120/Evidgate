// What this tab knows about its staff session. The server decides; this only remembers the last
// answer, and holds nothing that outlives the tab.

import { Injectable, signal } from '@angular/core';

import type { OperatorSession } from '../api/operator-wire';

export type SessionState =
  | { readonly status: 'unknown' }
  | { readonly status: 'signed-in'; readonly session: OperatorSession }
  | {
      readonly status: 'signed-out';
      /** `expired`: the server refused a session this tab had. */
      readonly cause: 'none' | 'signed-out' | 'expired';
    };

@Injectable({ providedIn: 'root' })
export class SessionStore {
  private readonly current = signal<SessionState>({ status: 'unknown' });
  readonly state = this.current.asReadonly();
  /** The console route a signed-out visitor asked for; kept in memory only. */
  private askedRoute: string | null = null;

  signedIn(session: OperatorSession): void {
    this.current.set({ status: 'signed-in', session });
  }

  signedOut(): void {
    this.askedRoute = null;
    this.current.set({ status: 'signed-out', cause: 'signed-out' });
  }

  lost(): void {
    const state = this.current();
    if (state.status === 'signed-out') return;
    this.current.set({
      status: 'signed-out',
      cause: state.status === 'signed-in' ? 'expired' : 'none',
    });
  }

  remember(route: string): void {
    this.askedRoute = route;
  }

  asked(): string | null {
    return this.askedRoute;
  }
}
