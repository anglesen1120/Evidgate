// Runs the built executable as a caller would and checks each answer against the published
// response schema. The specs using it need `dist` to be built first.
import { spawn } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

import { Ajv2020 } from 'ajv/dist/2020.js';
import { expect } from 'vitest';

export const PACKAGE_DIR = fileURLToPath(new URL('..', import.meta.url));
export const CLI = fileURLToPath(new URL('../dist/cli.js', import.meta.url));

export function contract(path: string): unknown {
  const url = new URL(`../../../contracts/healing/${path}`, import.meta.url);
  return JSON.parse(readFileSync(url, 'utf8'));
}

const ajv = new Ajv2020({ allErrors: true, allowUnionTypes: true, strictRequired: false });
for (const name of ['healing-patch', 'validation-request', 'validation-response']) {
  ajv.addSchema(contract(`${name}.v1.json`) as object);
}

export function schemaErrors(name: 'request' | 'response', value: unknown): string {
  const id = `https://evidgate.dev/contracts/healing/validation-${name}.v1.json`;
  return ajv.validate(id, value) ? '' : ajv.errorsText();
}

export interface Run {
  readonly status: number | null;
  readonly stdout: string;
  readonly stderr: string;
  readonly ms: number;
}

export interface RunOptions {
  /** Node arguments; the executable alone by default. */
  readonly args?: readonly string[];
  readonly env?: NodeJS.ProcessEnv;
  /** Leave standard input open after writing. */
  readonly open?: boolean;
}

export function runNode(input: string | Uint8Array, options: RunOptions = {}): Promise<Run> {
  return new Promise((resolve, reject) => {
    const started = performance.now();
    const { args = [CLI], env = process.env, open = false } = options;
    const child = spawn(process.execPath, args, { env });
    const stdout: Buffer[] = [];
    const stderr: Buffer[] = [];
    child.stdout.on('data', (chunk: Buffer) => stdout.push(chunk));
    child.stderr.on('data', (chunk: Buffer) => stderr.push(chunk));
    child.once('error', reject);
    child.once('close', (status) => {
      resolve({
        status,
        stdout: Buffer.concat(stdout).toString('utf8'),
        stderr: Buffer.concat(stderr).toString('utf8'),
        ms: performance.now() - started,
      });
    });
    // The child stops reading an oversize input, which breaks the pipe under this write.
    child.stdin.on('error', () => undefined);
    if (open) child.stdin.write(input);
    else child.stdin.end(input);
  });
}

/** The one response line, after checking it is the only output and fits the schema. */
export function responseOf(run: Run): Readonly<Record<string, unknown>> {
  expect(run.stderr).toBe('');
  expect(run.stdout.indexOf('\n')).toBe(run.stdout.length - 1);
  const response = JSON.parse(run.stdout) as Record<string, unknown>;
  expect(schemaErrors('response', response)).toBe('');
  return response;
}
