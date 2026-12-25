// The exit-code registry shared with `gate` (contracts/cli.md). Auth and configuration
// subcodes never change the exit code; they surface only as the stderr `error.code`.

/**
 * Process exit codes. `Ok`/`Fail`/`Inconclusive` are the gate verdicts; every tool, usage,
 * configuration, transport or auth error is `Error`. `Canceled` and `ShardTimeout` are the
 * two stop reasons a shard can end on, and win over the child's own code.
 */
export const ExitCode = {
  /** Success / gate PASS. */
  Ok: 0,
  /** Gate FAIL. */
  Fail: 1,
  /** Gate INCONCLUSIVE. */
  Inconclusive: 2,
  /** Tool, usage, configuration, transport or auth error. */
  Error: 3,
  /** The run was canceled while the shard ran. */
  Canceled: 4,
  /** The shard ran past its `shard_max_duration` limit. */
  ShardTimeout: 5,
} as const;

/** A code the CLI chooses (`Ok`..`ShardTimeout`); every command but `runs exec` returns one. */
export type ExitCode = (typeof ExitCode)[keyof typeof ExitCode];

declare const childExitCodeBrand: unique symbol;

/**
 * A status `runs exec` passes through from the command it ran. The brand keeps any other
 * command from returning an unregistered number while `main` still reports both kinds.
 */
export type ChildExitCode = number & { readonly [childExitCodeBrand]: true };

/** What `main` and a command may return: a registered code or `runs exec`'s passthrough. */
export type ProcessExitCode = ExitCode | ChildExitCode;

/** Marks an arbitrary child status (0..255, or `128 + signal`) for `runs exec`. */
export function childExitCode(code: number): ChildExitCode {
  return code as ChildExitCode;
}

/**
 * 10–19 are reserved for replay and are not emitted by any command yet.
 */
export const reservedExitCodeRange = { min: 10, max: 19 } as const;
