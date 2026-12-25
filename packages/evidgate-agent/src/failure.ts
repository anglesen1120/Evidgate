// The one line a command prints for a failure: a known refusal's code and hint, or an internal error,
// through the shared redactor so no path or value a server chose reaches the terminal whole.
import { CliError, formatCliError, redact } from '@evidgate/cli/shared';

export function failureText(error: unknown): string {
  const known =
    error instanceof CliError
      ? error
      : new CliError(error instanceof Error ? error.message : 'unexpected failure', {
          code: 'internal_error',
        });
  return `${redact(formatCliError(known))}\n`;
}
