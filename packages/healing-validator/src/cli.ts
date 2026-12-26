#!/usr/bin/env node
// `evidgate-healing-validator`: judges one patch request from standard input. It reads nothing
// else, neither a file nor the environment, and opens no connection.
import { writeSync } from 'node:fs';

import { readBoundedInput } from './jsonLine.js';
import { answerFor } from './protocol.js';

// With the verdict's own budget this keeps the whole process inside 30 seconds.
const READ_DEADLINE_MS = 3_000;
const INTERNAL_FAILURE_EXIT = 1;

/**
 * Fixed text: an error's message or stack may quote either script. It ends the process at once:
 * with both pipes closed by the caller, each failed write would otherwise report itself again.
 */
function fail(): void {
  try {
    writeSync(process.stderr.fd, 'evidgate-healing-validator: internal failure\n');
  } finally {
    process.exit(INTERNAL_FAILURE_EXIT);
  }
}

async function main(): Promise<void> {
  const answer = answerFor(await readBoundedInput(process.stdin, READ_DEADLINE_MS));
  process.exitCode = answer.exitCode;
  process.stdout.write(answer.line);
}

process.on('uncaughtException', fail);
main().catch(fail);
