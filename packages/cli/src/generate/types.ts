// The shapes shared by the session guard, the binding engine, the emitter and the command.
import type { Page } from '@playwright/test';

export type StepReason =
  | 'navigation_only'
  | 'data_setup'
  | 'assertion_on_absence'
  | 'ambiguous_match'
  | 'no_candidate'
  | 'element_not_reached'
  | 'origin_refused'
  | 'model_unmapped'
  | 'pre_check_failed'
  | 'capture_unavailable';

export type Locator =
  | { readonly strategy: 'role'; readonly value: string; readonly name: string }
  | { readonly strategy: 'label' | 'testid' | 'text' | 'css'; readonly value: string };

/** One line of emitted code. `path` is '' for the environment's base URL, else starts with '/'. */
export type Operation =
  | { readonly op: 'goto'; readonly path: string }
  | { readonly op: 'click' | 'check' | 'uncheck' | 'hover'; readonly target: Locator }
  | { readonly op: 'fill' | 'select'; readonly target: Locator; readonly value: string }
  | { readonly op: 'expectVisible' | 'expectHidden'; readonly target: Locator }
  | { readonly op: 'expectValue'; readonly target: Locator; readonly value: string }
  | { readonly op: 'expectUrl'; readonly path: string };

export interface BoundStep {
  /** 1-based position in the case. */
  readonly no: number;
  /** The case step's action text: untrusted, only ever printed as a string literal. */
  readonly title: string;
  readonly state: 'bound' | 'unbound' | 'not_applicable';
  /** Set exactly when `state` is not `bound`. */
  readonly reason?: StepReason;
  /** Empty when unbound. */
  readonly operations: readonly Operation[];
}

export interface CaseStep {
  readonly no: number;
  readonly action: string;
  readonly expected: string;
}

export interface ExplorationCaps {
  readonly pages: number;
  readonly steps: number;
  readonly seconds: number;
  readonly dom_bytes: number;
}

/** A headless browser whose every connection is checked against the approved origins. */
export interface ExplorationSession {
  readonly page: Page;
  /** `path` is '' for the base URL, else relative to it. Throws when refused or over a cap. */
  goto(path: string): Promise<void>;
  /** Waits for the page to settle, then throws if a cap is exceeded or the main frame left the origins. */
  checkpoint(): Promise<void>;
  /** True when a frame or subresource was refused since the previous call. */
  takeRefusal(): boolean;
  /** Wall-clock budget left in ms (at least 1); the timeout for any single browser call. */
  remainingMs(): number;
  /**
   * Runs `work` inside the seconds cap: rejects with `exploration_failed` (and closes the
   * browser) when the cap passes first, or at once when it already has.
   */
  withinDeadline<T>(work: () => Promise<T>): Promise<T>;
  close(): Promise<void>;
}
