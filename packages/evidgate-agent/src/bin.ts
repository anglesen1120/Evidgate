#!/usr/bin/env node
import { parseArgs } from 'node:util';

import { check } from './check.js';

const usage = 'usage: evidgate-agent check [--config <file>]\n';

/** The command and configuration path, or undefined for anything else. */
function commandLine(args: readonly string[]): string | undefined {
  try {
    const { values, positionals } = parseArgs({
      args: [...args],
      options: { config: { type: 'string', default: 'evidgate-agent.yaml' } },
      allowPositionals: true,
    });
    return positionals.length === 1 && positionals[0] === 'check' ? values.config : undefined;
  } catch {
    return undefined;
  }
}

const configPath = commandLine(process.argv.slice(2));
if (configPath === undefined) {
  process.stderr.write(usage);
  process.exitCode = 3;
} else {
  process.exitCode = await check({
    configPath,
    env: process.env,
    stdout: (text) => process.stdout.write(text),
    stderr: (text) => process.stderr.write(text),
  });
}
