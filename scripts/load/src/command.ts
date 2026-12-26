// Runs one command: write the JSON result, print one summary line, choose the exit code.
// Everything that reaches a file or a stream passes the CLI redactor.
import { CliError, formatCliError, redact } from '@evidgate/cli/shared';

import { parseCommand, type Command } from './args.js';
import { runBurst } from './burst.js';
import { Refusal, StepFailure } from './errors.js';
import { probeFailureLines, runRefusals } from './refusals.js';
import { burstFailed, failureLines, summaryLine } from './report.js';
import type { Runtime } from './runtime.js';

export const exitOk = 0;
export const exitFailed = 1;
export const exitRefused = 2;

export async function runCommand(argv: readonly string[], runtime: Runtime): Promise<number> {
  try {
    return await execute(parseCommand(argv), runtime);
  } catch (error) {
    if (error instanceof Refusal) {
      runtime.stderr(redact(`load: refused: ${error.message}\n`));
      return exitRefused;
    }
    runtime.stderr(redact(`load: failed: ${describe(error)}\n`));
    return exitFailed;
  }
}

function describe(error: unknown): string {
  if (error instanceof StepFailure) {
    return `${error.message}: ${describe(error.cause)}`;
  }
  if (error instanceof CliError) {
    return formatCliError(error).trim();
  }
  return error instanceof Error ? error.message : 'unexpected failure';
}

function printFailures(runtime: Runtime, lines: readonly string[]): void {
  for (const line of lines) {
    runtime.stderr(redact(`load: failed: ${line}\n`));
  }
}

async function execute(command: Command, runtime: Runtime): Promise<number> {
  const write = (value: unknown): Promise<void> =>
    runtime.writeFile(command.output, `${redact(JSON.stringify(value, null, 2))}\n`);
  if (command.name === 'burst') {
    const { result, serverErrors } = await runBurst(runtime, command);
    await write(result);
    printFailures(runtime, failureLines(result));
    runtime.stdout(redact(`${summaryLine(result, serverErrors)}\n`));
    return burstFailed(result, serverErrors) ? exitFailed : exitOk;
  }
  const report = await runRefusals(runtime, command);
  await write(report);
  printFailures(runtime, probeFailureLines(report));
  const verdicts = `quota=${report.quota.ok} duplicate=${report.duplicate.ok} oversize=${report.oversize.ok}`;
  runtime.stdout(redact(`${report.ok ? 'OK' : 'FAIL'} refusals: ${verdicts}\n`));
  return report.ok ? exitOk : exitFailed;
}
