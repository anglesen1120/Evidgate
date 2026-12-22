import { newUuid } from '../../../core/http/random-id';
import type { ApiError } from '../../../core/http/api-error';

/**
 * One Idempotency-Key per user intent: an identical retry reuses it, any other request mints a
 * new one. A definitive refusal ends the intent, so the corrected request is a new action.
 */
export class KeyedIntent {
  private serialized = '';
  private key = '';

  keyFor(request: unknown): string {
    const next = JSON.stringify(request);
    if (next !== this.serialized) {
      this.serialized = next;
      this.key = newUuid();
    }
    return this.key;
  }

  settle(failure: ApiError | null): void {
    if (failure?.retryable) return;
    this.serialized = '';
    this.key = '';
  }
}
