// Entry point: `node scripts/load/dist/main.js burst|refusals ...` with the real effects.
import { randomUUID } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';
import { performance } from 'node:perf_hooks';
import { setTimeout as delay } from 'node:timers/promises';

import { runCommand } from './command.js';

process.exitCode = await runCommand(process.argv.slice(2), {
  fetch,
  clock: {
    now: () => performance.timeOrigin + performance.now(),
    sleep: (milliseconds, signal) =>
      delay(milliseconds, undefined, signal === undefined ? {} : { signal }),
  },
  random: Math.random,
  uuid: randomUUID,
  env: process.env,
  readFile: (path) => readFile(path, 'utf8'),
  writeFile: (path, text) => writeFile(path, text, { mode: 0o600 }),
  stdout: (text) => process.stdout.write(text),
  stderr: (text) => process.stderr.write(text),
});
