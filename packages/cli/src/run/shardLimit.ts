// The shard time limit: one bounds check for the three places a value enters (`manifests
// build`, `run`, and the manifest file `runs exec` reads), so they cannot drift apart.
import { parseDuration } from '../duration.js';
import { CliError } from '../errors.js';

export const minShardMaxDurationSeconds = 60;
export const maxShardMaxDurationSeconds = 86_400;

/** Names the source only: the refused value is never echoed. */
function refusal(source: string): CliError {
  return new CliError(
    `${source} must be a whole number of seconds from ${minShardMaxDurationSeconds} to ` +
      `${maxShardMaxDurationSeconds}`,
    { code: 'shard_max_duration_invalid', hint: 'for example 30m or 2h; the limit is 1m to 24h' },
  );
}

/** The limit in seconds when `value` is a whole number in 60..86400, else a refusal. */
export function checkShardMaxDuration(value: unknown, source: string): number {
  const inBounds =
    typeof value === 'number' &&
    Number.isInteger(value) &&
    value >= minShardMaxDurationSeconds &&
    value <= maxShardMaxDurationSeconds;
  if (!inBounds) throw refusal(source);
  return value;
}

/** A `--shard-max-duration` flag value in the shared `<n>[s|m|h]` grammar, as seconds. */
export function parseShardMaxDurationFlag(raw: string): number {
  const parsed = parseDuration(raw, Number.MAX_SAFE_INTEGER);
  return checkShardMaxDuration(
    parsed.ok ? parsed.milliseconds / 1000 : undefined,
    '--shard-max-duration',
  );
}
