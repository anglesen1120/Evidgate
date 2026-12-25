// A refusal collect decides before anything is uploaded. `violation` marks a refusal of the
// artifact policy (allow-list, kind, size, path safety), which the job's violation count keeps;
// a missing or unreadable file is a failure to collect, not a policy violation.
import { CliError } from '@evidgate/cli/shared';

export class CollectRefusal extends Error {
  constructor(
    readonly code: string,
    readonly violation: boolean,
  ) {
    super(code);
    this.name = 'CollectRefusal';
  }
}

/** The code a failure is recorded under; a CLI or server refusal keeps its own code. */
export function codeOf(error: unknown, fallback: string): string {
  if (error instanceof CliError) return error.code;
  if (typeof error === 'object' && error !== null && 'code' in error) {
    const { code } = error;
    if (typeof code === 'string') return code;
  }
  return fallback;
}
