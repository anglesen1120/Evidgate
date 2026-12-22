import { linkedSignal, type Signal, type WritableSignal } from '@angular/core';

export interface TargetOutcome<T> {
  readonly state: WritableSignal<T>;
  /** Writes `change` only while `forKey` is still the open target; false once the visitor moved on. */
  patch(forKey: string | undefined, change: Partial<T>): boolean;
}

/**
 * State that describes what happened to one requirement (a saved version, a refusal, a page
 * cursor). It starts over whenever the open target changes, so a result that belongs to one
 * requirement is never shown on the next. `arrive` may seed the state a target starts with.
 */
export function targetOutcome<T extends object>(args: {
  readonly key: Signal<string | undefined>;
  readonly empty: T;
  readonly arrive?: (key: string | undefined) => T | null;
}): TargetOutcome<T> {
  const state = linkedSignal<string | undefined, T>({
    source: args.key,
    computation: (key) => args.arrive?.(key) ?? args.empty,
  });
  return {
    state,
    patch(forKey, change) {
      if (args.key() !== forKey) return false;
      state.update((current) => ({ ...current, ...change }));
      return true;
    },
  };
}
