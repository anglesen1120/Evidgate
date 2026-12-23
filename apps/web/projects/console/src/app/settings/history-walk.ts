// The newest-first walk over a group's revisions, one keyset page at a time.

import { signal } from '@angular/core';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';
import { takeKeysetPage } from '@web/shared/keyset-walk';

import { unreadableAnswer } from '../api/operator-api';
import type { SettingsHistoryItem, SettingsHistoryPage } from '../api/operator-wire';

export class HistoryWalk {
  private readonly rows = signal<readonly SettingsHistoryItem[]>([]);
  private readonly cursor = signal<string | null>(null);
  private readonly pending = signal(false);
  private readonly failure = signal<ApiError | null>(null);
  readonly items = this.rows.asReadonly();
  readonly nextCursor = this.cursor.asReadonly();
  readonly loading = this.pending.asReadonly();
  readonly error = this.failure.asReadonly();
  private seen: ReadonlySet<string> = new Set();
  /** Counts first pages, so an older page that answers late is not appended to a newer walk. */
  private generation = 0;

  constructor(private readonly read: (cursor: string | null) => Promise<SettingsHistoryPage>) {}

  /** Starts over from a first page already read. */
  adopt(page: SettingsHistoryPage): void {
    this.generation++;
    this.pending.set(false);
    this.take(null, page);
  }

  reload(): Promise<void> {
    return this.fetch(null);
  }

  older(): Promise<void> {
    const cursor = this.cursor();
    return cursor === null || this.pending() ? Promise.resolve() : this.fetch(cursor);
  }

  private async fetch(cursor: string | null): Promise<void> {
    if (cursor === null) this.generation++;
    const generation = this.generation;
    this.pending.set(true);
    this.failure.set(null);
    try {
      const page = await this.read(cursor);
      if (generation === this.generation) this.take(cursor, page);
    } catch (failure) {
      if (!isApiRequestError(failure)) throw failure;
      if (generation === this.generation) this.failure.set(failure.error);
    } finally {
      if (generation === this.generation) this.pending.set(false);
    }
  }

  private take(cursor: string | null, page: SettingsHistoryPage): void {
    const step = takeKeysetPage({
      cursor,
      items: page.items,
      nextCursor: page.nextCursor,
      seen: this.seen,
      keyOf: (item) => item.id,
      refusals: {
        cursorRepeated: unreadableAnswer(200),
        pageWithoutNewRows: unreadableAnswer(200),
      },
    });
    if (step.outcome === 'refused') {
      this.failure.set(step.error);
      return;
    }
    this.failure.set(null);
    this.seen = step.seen;
    this.cursor.set(step.nextCursor);
    this.rows.update((rows) => (cursor === null ? step.fresh : [...rows, ...step.fresh]));
  }
}
