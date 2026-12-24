// The one organization whose data is on screen under a support grant, for the badge the top bar draws
// over such a view. The screen that reads the organization says so and takes it back.

import { Injectable, signal } from '@angular/core';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

/** The newest live billing grant of one organization. */
export interface LiveGrant {
  readonly orgId: string;
  readonly expiresAt: string;
}

/** Enough of an id to tell organizations apart; the whole id is shown once one is open. */
export const shortOrgId = (orgId: string): string => `…${escapeFormatChars(orgId.slice(-12))}`;

@Injectable({ providedIn: 'root' })
export class SupportAccess {
  private readonly shown = signal<LiveGrant | null>(null);
  readonly organization = this.shown.asReadonly();

  show(grant: LiveGrant): void {
    this.shown.set(grant);
  }

  clear(): void {
    this.shown.set(null);
  }
}
