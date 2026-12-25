// The one bounds rule for `shard_max_duration`: whole seconds 60..86400, shared by
// `manifests build`, `run`, and the manifest `runs exec` reads.
import { describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';

import { checkShardMaxDuration, parseShardMaxDurationFlag } from './shardLimit.js';

function refusalOf(run: () => unknown): CliError {
  try {
    run();
  } catch (error) {
    if (error instanceof CliError) return error;
    throw error;
  }
  throw new Error('expected a CliError');
}

describe('shard_max_duration bounds', () => {
  it('accepts the inclusive range 60..86400 seconds', () => {
    expect(checkShardMaxDuration(60, 'source')).toBe(60);
    expect(checkShardMaxDuration(1800, 'source')).toBe(1800);
    expect(checkShardMaxDuration(86_400, 'source')).toBe(86_400);
  });

  it('refuses anything else without echoing the value', () => {
    for (const value of [59, 86_401, 0, -60, 60.5, Number.NaN, Number.POSITIVE_INFINITY]) {
      const error = refusalOf(() => checkShardMaxDuration(value, 'the test limit'));
      expect(error.code).toBe('shard_max_duration_invalid');
      expect(error.message).toBe(
        'the test limit must be a whole number of seconds from 60 to 86400',
      );
    }
    for (const value of ['60', null, undefined, true]) {
      expect(refusalOf(() => checkShardMaxDuration(value, 'source')).code).toBe(
        'shard_max_duration_invalid',
      );
    }
  });

  it('parses the shared duration grammar as seconds', () => {
    expect(parseShardMaxDurationFlag('60')).toBe(60);
    expect(parseShardMaxDurationFlag('60s')).toBe(60);
    expect(parseShardMaxDurationFlag('30m')).toBe(1800);
    expect(parseShardMaxDurationFlag('2h')).toBe(7200);
    expect(parseShardMaxDurationFlag('24h')).toBe(86_400);
  });

  it('refuses an out-of-range or malformed flag value with its fixed message', () => {
    for (const raw of [
      '59',
      '59s',
      '86401',
      '25h',
      '0',
      '0m',
      '-60',
      '1.5m',
      '1d',
      '10m30s',
      ' 60',
      'abc',
      '',
    ]) {
      const error = refusalOf(() => parseShardMaxDurationFlag(raw));
      expect(error.code).toBe('shard_max_duration_invalid');
      expect(error.message).toBe(
        '--shard-max-duration must be a whole number of seconds from 60 to 86400',
      );
    }
  });
});
