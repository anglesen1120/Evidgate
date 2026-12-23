// Leaving the generation screen while a file is still on its way asks first. The page owns the
// question; this file holds the answer it waits for and the guard that waits.
import { signal } from '@angular/core';
import type { CanDeactivateFn } from '@angular/router';

import type { GenerationPage } from './generation.page';

export class LeaveQuestion {
  private readonly open = signal(false);
  readonly asking = this.open.asReadonly();
  private pending: { promise: Promise<boolean>; resolve: (leave: boolean) => void } | null = null;

  /** A second navigation while the question is open takes the same answer. */
  ask(): Promise<boolean> {
    if (this.pending !== null) return this.pending.promise;
    // The project's TS lib is ES2022, so the executor form returns the resolvers.
    let resolve!: (leave: boolean) => void;
    const promise = new Promise<boolean>((done) => {
      resolve = done;
    });
    this.pending = { promise, resolve };
    this.open.set(true);
    return promise;
  }

  answer(leave: boolean): void {
    this.pending?.resolve(leave);
    this.pending = null;
    this.open.set(false);
  }
}

/** A query or fragment change keeps the page; another path, or another project, leaves it. */
export const generationUploadGuard: CanDeactivateFn<GenerationPage> = (
  page,
  _route,
  current,
  next,
) => {
  const path = (url: string): string => new URL(url, 'http://route.invalid').pathname;
  return path(current.url) === path(next.url) || page.confirmLeave();
};
