// The effects the generator needs, injected so a spec is deterministic.
export interface Clock {
  /** Epoch milliseconds: the sender reads an HTTP-date `Retry-After` against it. */
  readonly now: () => number;
  readonly sleep: (milliseconds: number, signal?: AbortSignal) => Promise<void>;
}

export interface Runtime {
  readonly fetch: typeof fetch;
  readonly clock: Clock;
  readonly random: () => number;
  readonly uuid: () => string;
  readonly env: Readonly<Record<string, string | undefined>>;
  readonly readFile: (path: string) => Promise<string>;
  readonly writeFile: (path: string, text: string) => Promise<void>;
  readonly stdout: (text: string) => void;
  readonly stderr: (text: string) => void;
}

/** The deps shape the CLI's exchange, retry and send helpers accept. */
export function cliDeps(runtime: Runtime, fetchImpl: typeof fetch) {
  return {
    fetch: fetchImpl,
    now: runtime.clock.now,
    sleep: runtime.clock.sleep,
    random: runtime.random,
  };
}
