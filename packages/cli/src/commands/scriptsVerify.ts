// `evidgate scripts verify` — compares the script files of `--dir` with the hash list beside
// them. Local only: no token, no network. Each file's own code names what failed.
import { ExitCode } from '../exitCodes.js';
import { checkScriptsDir } from '../scripts/scriptCheck.js';

import { requiredFlag } from './eventsSendArgs.js';
import { usageError } from './eventsSendErrors.js';

import type { CommandContext, CommandDefinition, ParsedValues } from './index.js';
import type { Io } from '../redact.js';

const controlOrFormat = /[\p{Cc}\p{Cf}]/u;

function directoryFlag(values: ParsedValues): string {
  const raw = requiredFlag(values, 'dir');
  if (controlOrFormat.test(raw)) throw usageError('--dir must be a single, non-empty path');
  return raw;
}

function writeOutput(io: Io, json: boolean, verified: number): void {
  io.stdout(json ? `${JSON.stringify({ verified })}\n` : `verified=${verified}\n`);
}

async function runScriptsVerify(context: CommandContext): Promise<ExitCode> {
  const directory = directoryFlag(context.values);
  const verified = (await checkScriptsDir(directory)).length;
  writeOutput(context.io, context.config.json, verified);
  return ExitCode.Ok;
}

export const scriptsVerifyCommand: CommandDefinition = {
  name: 'scripts verify',
  summary: 'check the pulled script files against their hash list',
  requireToken: false,
  options: { dir: { type: 'string', multiple: true } },
  run: runScriptsVerify,
};
