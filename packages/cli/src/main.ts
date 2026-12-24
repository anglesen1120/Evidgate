// The pure entry point. `main` takes argv, the environment, the two output writers and
// the optional exchange seams, and returns the exit code; the shim `bin.ts` owns the
// process-level `process.exitCode` write. Every write goes through a redacting writer so a
// secret cannot reach stdout/stderr; the one exception is the `::add-mask::` line, written
// to the raw stdout.
import { parseArgs, type ParseArgsOptionsConfig } from 'node:util';

import { setCacheWarningWriter } from './auth/tokenCache.js';
import {
  resolveCommand,
  usageText,
  type CliDeps,
  type CommandDefinition,
  type ParsedValues,
} from './commands/index.js';
import {
  formatConfigForVerbose,
  registerEnvSecrets,
  resolveConfig,
  type ConfigFlags,
} from './config.js';
import {
  CliError,
  escapeControlCharacters,
  formatCliError,
  formatInternalError,
  prefixStderrLines,
} from './errors.js';
import { ExitCode, type ProcessExitCode } from './exitCodes.js';
import { createRedactingIo, redact, resetSecrets, type Io } from './redact.js';
import { readCliVersion } from './version.js';

const helpHint = "run 'evidgate --help' for usage";

/** Options every command accepts; a command's own `options` are merged on top. */
const globalOptions: ParseArgsOptionsConfig = {
  help: { type: 'boolean', short: 'h' },
  version: { type: 'boolean' },
  verbose: { type: 'boolean' },
  json: { type: 'boolean' },
  'api-url': { type: 'string' },
  project: { type: 'string' },
};

interface ParsedArguments {
  readonly values: ParsedValues;
  readonly positionals: string[];
  /** Everything after a literal `--`, untouched; `undefined` when `--` was absent. */
  readonly commandArgv?: readonly string[];
}

export async function main(
  argv: readonly string[],
  env: Readonly<Record<string, string | undefined>>,
  io: Io,
  deps: CliDeps = {},
): Promise<ProcessExitCode> {
  // Register every secret before any argument parsing, so a usage error that echoes a
  // secret value is still redacted (contracts/cli.md §6).
  resetSecrets();
  registerEnvSecrets(env);
  const output = createRedactingIo(io);
  // A token cache that cannot be written is a warning, not a failure: it reaches this same
  // redacting writer once per invocation (contracts/cli.md §7).
  setCacheWarningWriter((line) => output.stderr(line));
  // The mask line must reach the runner verbatim, so it is written to the RAW stdout.
  // `redact(value) !== value` is true only for a registered secret, and the CR/LF guard
  // keeps a value from forging a second workflow command.
  const maskSecret = (value: string): void => {
    if (value.length > 0 && !/[\r\n]/.test(value) && redact(value) !== value) {
      io.stdout(`::add-mask::${value}\n`);
    }
  };
  let verbose = false;
  try {
    const global = parseGlobal(argv);
    verbose = global.values.verbose === true;
    if (
      global.values.help === true ||
      (global.positionals.length === 1 && global.positionals[0] === 'help')
    ) {
      output.stdout(usageText);
      return ExitCode.Ok;
    }
    if (global.values.version === true) {
      output.stdout(`${readCliVersion()}\n`);
      return ExitCode.Ok;
    }
    const resolved = resolveCommand(global.positionals);
    if (resolved === undefined) {
      const text = global.positionals.join(' ');
      throw new CliError(text.length === 0 ? 'no command given' : `unknown command '${text}'`, {
        code: 'usage',
        hint: helpHint,
      });
    }
    const parsed = parseCommand(argv, resolved.command);
    const rest = parsed.positionals.slice(resolved.words);
    if (rest.length > 0 && resolved.command.positionals === undefined) {
      throw new CliError(`unexpected argument '${rest[0] ?? ''}'`, {
        code: 'usage',
        hint: helpHint,
      });
    }
    const config = resolveConfig({
      env,
      flags: toConfigFlags(parsed.values),
      requireToken: resolved.command.requireToken,
    });
    // A command's own pre-flight check runs before the `--verbose` dump, so a refused
    // configuration is never echoed by that dump.
    resolved.command.validateConfig?.(config);
    if (config.verbose) {
      output.stderr(prefixStderrLines(`${formatConfigForVerbose(config)}\n`));
    }
    return await resolved.command.run({
      config,
      io: output,
      env,
      values: parsed.values,
      positionals: rest,
      deps,
      maskSecret,
      ...(parsed.commandArgv === undefined ? {} : { commandArgv: parsed.commandArgv }),
    });
  } catch (error) {
    return reportError(error, output, verbose);
  }
}

/**
 * First parse pass: global options only, tolerant of unknown options so a per-command
 * flag does not fail before the command is known. Only the positionals (and the global
 * `--help`/`--version`/`--verbose` flags) are used from this pass.
 */
function parseGlobal(argv: readonly string[]): ParsedArguments {
  try {
    const { values, tokens } = parseArgs({
      args: [...argv],
      options: globalOptions,
      allowPositionals: true,
      strict: false,
      tokens: true,
    });
    const separator = tokens.findIndex((token) => token.kind === 'option-terminator');
    const leading = separator < 0 ? tokens : tokens.slice(0, separator);
    const positionals = leading.flatMap((token) =>
      token.kind === 'positional' ? [token.value] : [],
    );
    return { values, positionals };
  } catch (error) {
    throw usageError(error);
  }
}

/** Second parse pass: the global options merged with the command's own, strict. */
function parseCommand(argv: readonly string[], command: CommandDefinition): ParsedArguments {
  try {
    const { values, positionals, tokens } = parseArgs({
      args: [...argv],
      options: { ...globalOptions, ...command.options },
      allowPositionals: true,
      strict: true,
      tokens: true,
    });
    const separator = tokens.findIndex((token) => token.kind === 'option-terminator');
    const commandArgv =
      separator < 0
        ? undefined
        : tokens
            .slice(separator + 1)
            .flatMap((token) => (token.kind === 'positional' ? [token.value] : []));
    return { values, positionals, ...(commandArgv === undefined ? {} : { commandArgv }) };
  } catch (error) {
    throw usageError(error);
  }
}

function usageError(error: unknown): CliError {
  const message = error instanceof Error ? error.message.split('\n')[0] : undefined;
  return new CliError(message ?? 'invalid arguments', { code: 'usage', hint: helpHint });
}

function toConfigFlags(values: ParsedValues): ConfigFlags {
  const flags: ConfigFlags = {};
  const apiUrl = values['api-url'];
  if (typeof apiUrl === 'string') {
    flags.apiUrl = apiUrl;
  }
  const project = values.project;
  if (typeof project === 'string') {
    flags.project = project;
  }
  if (values.verbose === true) {
    flags.verbose = true;
  }
  if (values.json === true) {
    flags.json = true;
  }
  return flags;
}

function reportError(error: unknown, io: Io, verbose: boolean): ExitCode {
  if (error instanceof CliError) {
    io.stderr(prefixStderrLines(`${formatCliError(error)}\n`));
    return ExitCode.Error;
  }
  io.stderr(prefixStderrLines(`${formatInternalError(error)}\n`));
  if (verbose && error instanceof Error && error.stack !== undefined) {
    io.stderr(
      prefixStderrLines(`${error.stack.split('\n').map(escapeControlCharacters).join('\n')}\n`),
    );
  }
  return ExitCode.Error;
}
