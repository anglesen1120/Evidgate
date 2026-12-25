import { describe, expect, it } from 'vitest';

import { captureCliError } from '../commands/cliSpec.testing.js';
import { readRunArgs } from './runArgs.js';

import type { ParsedValues } from '../commands/index.js';

const suiteRevision = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const environmentRevision = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const scriptA = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
const scriptB = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';

function flags(extra: ParsedValues = {}): ParsedValues {
  return {
    'suite-revision': [suiteRevision],
    'environment-revision-id': [environmentRevision],
    ...extra,
  };
}

describe('readRunArgs', () => {
  it('ReadRunArgs_RequiredFlagsOnly_UsesDefaultTargetEnvAndOneShard', () => {
    const args = readRunArgs(flags(), [], {});

    expect(args).toEqual({
      scripts: [],
      suiteRevision,
      targetEnv: 'default',
      build: { targetEnvs: ['default'], shards: 1, environmentRevisionId: environmentRevision },
    });
  });

  it('ReadRunArgs_AllFlags_ReturnsThemAndLowerCasesTheIds', () => {
    const args = readRunArgs(
      flags({
        'suite-revision': [suiteRevision.toUpperCase()],
        'environment-revision-id': [environmentRevision.toUpperCase()],
        script: [scriptA.toUpperCase(), scriptB],
        grep: ['@smoke'],
        'playwright-project': ['chromium'],
        config: ['e2e/playwright.config.ts'],
      }),
      [],
      {},
    );

    expect(args.suiteRevision).toBe(suiteRevision);
    expect(args.build.environmentRevisionId).toBe(environmentRevision);
    expect(args.scripts).toEqual([scriptA, scriptB]);
    expect(args.grep).toBe('@smoke');
    expect(args.playwrightProject).toBe('chromium');
    expect(args.config).toBe('e2e/playwright.config.ts');
  });

  it.each([
    ['suite-revision', { 'suite-revision': undefined }],
    ['suite-revision', { 'suite-revision': ['not-a-uuid'] }],
    ['environment-revision-id', { 'environment-revision-id': undefined }],
    ['environment-revision-id', { 'environment-revision-id': [`${environmentRevision}0`] }],
    ['suite-revision', { 'suite-revision': [''] }],
  ])('ReadRunArgs_BadRequiredFlag_%s_RefusesWithUsage', (flag, override) => {
    const error = captureCliError(() => readRunArgs(flags(override), [], {}));

    expect(error.code).toBe('usage');
    expect(error.message).toContain(`--${flag}`);
  });

  it('ReadRunArgs_ScriptThatIsNotAUuid_RefusesWithUsage', () => {
    const error = captureCliError(() => readRunArgs(flags({ script: [scriptA, 'login'] }), [], {}));

    expect(error.code).toBe('usage');
    expect(error.message).toContain('--script');
  });

  it.each(['grep', 'playwright-project', 'config'])(
    'ReadRunArgs_EmptySingleUseFlag_%s_RefusesWithUsage',
    (flag) => {
      const error = captureCliError(() => readRunArgs(flags({ [flag]: [''] }), [], {}));

      expect(error.code).toBe('usage');
      expect(error.message).toContain(`--${flag}`);
    },
  );

  it.each([
    ['grep', ['a', 'b']],
    ['playwright-project', ['chromium', 'firefox']],
    ['config', ['one.config.ts', 'two.config.ts']],
    ['suite-revision', [suiteRevision, scriptA]],
    ['environment-revision-id', [environmentRevision, scriptA]],
    ['grep', ['same', 'same']],
  ])('ReadRunArgs_RepeatedSingleUseFlag_%s_RefusesWithUsage', (flag, given) => {
    const error = captureCliError(() => readRunArgs(flags({ [flag]: given }), [], {}));

    expect(error.code).toBe('usage');
    expect(error.message).toContain(`--${flag}`);
  });

  it('ReadRunArgs_PositionalArgument_RefusesWithUsage', () => {
    const error = captureCliError(() => readRunArgs(flags(), ['tests/login.spec.ts'], {}));

    expect(error.code).toBe('usage');
  });

  it.each([
    ['staging', 'staging'],
    ['  qa-2 ', 'qa-2'],
    ['', 'default'],
    ['   ', 'default'],
  ])('ReadRunArgs_TargetEnvFromEnvironment_%j_Yields_%s', (given, expected) => {
    const args = readRunArgs(flags(), [], { EVIDGATE_TARGET_ENV: given });

    expect(args.targetEnv).toBe(expected);
    expect(args.build.targetEnvs).toEqual([expected]);
  });

  it.each(['Staging', 'qa env', '-lead', 'a'.repeat(65), 'a/b'])(
    'ReadRunArgs_InvalidTargetEnv_%j_RefusesWithInvalidConfig',
    (given) => {
      const error = captureCliError(() => readRunArgs(flags(), [], { EVIDGATE_TARGET_ENV: given }));

      expect(error.code).toBe('invalid_config');
    },
  );

  it('ReadRunArgs_ShardMaxDuration_IsParsedIntoTheBuildFlags', () => {
    const args = readRunArgs(flags({ 'shard-max-duration': ['30m'] }), [], {});

    expect(args.build.shardMaxDuration).toBe(1800);
  });

  it.each(['59', '86401', '1.5m', 'nope'])(
    'ReadRunArgs_ShardMaxDuration_%s_RefusesWithShardMaxDurationInvalid',
    (raw) => {
      const error = captureCliError(() =>
        readRunArgs(flags({ 'shard-max-duration': [raw] }), [], {}),
      );

      expect(error.code).toBe('shard_max_duration_invalid');
    },
  );

  it('ReadRunArgs_RepeatedShardMaxDuration_RefusesWithUsage', () => {
    const error = captureCliError(() =>
      readRunArgs(flags({ 'shard-max-duration': ['60', '120'] }), [], {}),
    );

    expect(error.code).toBe('usage');
  });
});
