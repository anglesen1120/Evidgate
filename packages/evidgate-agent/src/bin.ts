#!/usr/bin/env node
import { parseArgs } from 'node:util';

import { check } from './check.js';
import { run } from './run.js';

const usage = 'usage: evidgate-agent <check|run> [--config <file>]\n';

interface CommandLine {
  readonly command: 'check' | 'run';
  readonly configPath: string;
}

/** The command and configuration path, or undefined for anything else. */
function commandLine(args: readonly string[]): CommandLine | undefined {
  try {
    const { values, positionals } = parseArgs({
      args: [...args],
      options: { config: { type: 'string', default: 'evidgate-agent.yaml' } },
      allowPositionals: true,
    });
    const command = positionals.length === 1 ? positionals[0] : undefined;
    if (command !== 'check' && command !== 'run') {
      return undefined;
    }
    return { command, configPath: values.config };
  } catch {
    return undefined;
  }
}

const parsed = commandLine(process.argv.slice(2));
if (parsed === undefined) {
  process.stderr.write(usage);
  process.exitCode = 3;
} else {
  const options = {
    configPath: parsed.configPath,
    env: process.env,
    stdout: (text: string) => process.stdout.write(text),
    stderr: (text: string) => process.stderr.write(text),
  };
  process.exitCode = parsed.command === 'check' ? await check(options) : await run(options);
}
