// The `run` flags and environment, checked before any token, process or request.
import { flagValue, requiredFlag, uuidPattern } from '../commands/eventsSendArgs.js';
import { readBuildFlags, targetEnvPattern } from '../commands/manifestsBuildArgs.js';
import { CliError } from '../errors.js';
import { defaultTargetEnv } from '../manifestEmit.js';

import type { BuildFlags } from '../commands/manifestsBuildArgs.js';
import type { ParsedValues } from '../commands/index.js';

export const runOptions = {
  grep: { type: 'string', multiple: true },
  script: { type: 'string', multiple: true },
  'playwright-project': { type: 'string', multiple: true },
  config: { type: 'string', multiple: true },
  'suite-revision': { type: 'string', multiple: true },
  'environment-revision-id': { type: 'string', multiple: true },
  'shard-max-duration': { type: 'string', multiple: true },
} as const;

export interface RunArgs {
  readonly grep?: string;
  readonly scripts: readonly string[];
  readonly playwrightProject?: string;
  readonly config?: string;
  readonly suiteRevision: string;
  readonly targetEnv: string;
  /** One target environment and one shard, as the local run executes them. */
  readonly build: BuildFlags;
}

function usage(message: string): CliError {
  return new CliError(message, { code: 'usage', hint: "run 'evidgate --help' for usage" });
}

function uuidFlag(values: ParsedValues, flag: string): string {
  const value = requiredFlag(values, flag);
  if (!uuidPattern.test(value)) throw usage(`--${flag} must be a UUID`);
  return value.toLowerCase();
}

/** An optional single-use flag that must say something when given. */
function textFlag(values: ParsedValues, flag: string): string | undefined {
  const value = flagValue(values, flag);
  if (value === '') throw usage(`--${flag} must not be empty`);
  return value;
}

function scriptFlags(values: ParsedValues): string[] {
  const raw = values['script'] ?? [];
  return (Array.isArray(raw) ? raw : [raw]).map((value) => {
    if (typeof value !== 'string' || !uuidPattern.test(value)) {
      throw usage('--script must be a UUID');
    }
    return value.toLowerCase();
  });
}

export function readRunArgs(
  values: ParsedValues,
  positionals: readonly string[],
  env: Readonly<Record<string, string | undefined>>,
): RunArgs {
  if (positionals.length > 0) throw usage('run takes flags only');
  const targetEnv = env['EVIDGATE_TARGET_ENV']?.trim() || defaultTargetEnv;
  if (!targetEnvPattern.test(targetEnv)) {
    throw new CliError('EVIDGATE_TARGET_ENV is not a valid target environment name', {
      code: 'invalid_config',
    });
  }
  const grep = textFlag(values, 'grep');
  const playwrightProject = textFlag(values, 'playwright-project');
  const config = textFlag(values, 'config');
  const shardMaxDuration = flagValue(values, 'shard-max-duration');
  return {
    scripts: scriptFlags(values),
    suiteRevision: uuidFlag(values, 'suite-revision'),
    targetEnv,
    build: readBuildFlags({
      'environment-revision-id': [uuidFlag(values, 'environment-revision-id')],
      'target-env': [targetEnv],
      ...(shardMaxDuration === undefined ? {} : { 'shard-max-duration': [shardMaxDuration] }),
    }),
    ...(grep === undefined ? {} : { grep }),
    ...(playwrightProject === undefined ? {} : { playwrightProject }),
    ...(config === undefined ? {} : { config }),
  };
}
