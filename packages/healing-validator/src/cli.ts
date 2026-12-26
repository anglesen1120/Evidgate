#!/usr/bin/env node
// `evidgate-healing-validator`: judges one patch request from standard input. It reads nothing
// else, neither a file nor the environment, and opens no connection.
import { readBoundedInput } from './jsonLine.js';
import { answerFor } from './protocol.js';

// With the verdict's own budget this keeps the whole process inside 30 seconds.
const READ_DEADLINE_MS = 3_000;
const INTERNAL_FAILURE_EXIT = 1;

/** Fixed text: an error's message or stack may quote either script. */
function fail(): void {
  process.exitCode = INTERNAL_FAILURE_EXIT;
  process.stderr.write('evidgate-healing-validator: internal failure\n');
}

async function main(): Promise<void> {
  const answer = answerFor(await readBoundedInput(process.stdin, READ_DEADLINE_MS));
  process.exitCode = answer.exitCode;
  process.stdout.write(answer.line);
}

process.on('uncaughtException', fail);
main().catch(fail);
