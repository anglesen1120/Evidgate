// The reasons the server puts on a refused sign-in. The raw value is never shown: an unknown one
// reads as the general "could not be verified" message.

const REASONS = ['refused', 'attempt', 'unavailable', 'throttled', 'closed'] as const;

export type Reason = (typeof REASONS)[number];

export interface Refusal {
  readonly reason: Reason;
  /** Whole seconds to wait; `null` when the server named none that can be read. */
  readonly wait: number | null;
}

export function readRefusal(reason: unknown, wait: unknown): Refusal | null {
  if (reason === undefined) return null;
  return {
    reason: REASONS.find((known) => known === reason) ?? 'attempt',
    wait: typeof wait === 'string' && /^[1-9]\d{0,4}$/.test(wait) ? Number(wait) : null,
  };
}
