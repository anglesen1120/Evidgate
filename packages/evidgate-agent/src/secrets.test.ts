// A job's `secret:<name>` references resolve only from the agent's own configured sources, and
// the resolved value is masked everywhere except `reveal`, by the redactor too.
import { inspect } from 'node:util';

import { redact, redacted, resetSecrets } from '@evidgate/cli/shared';
import { beforeEach, describe, expect, it } from 'vitest';

import { createLogSink } from './logSink.testing.js';
import { useScratchDirectory } from './scratchDirectory.testing.js';
import { resolveSecrets, SecretValue, type SecretResolution } from './secrets.js';
import type { SecretSource } from './config.js';

const scratch = useScratchDirectory();

beforeEach(() => {
  resetSecrets();
});

function failureOf(resolution: SecretResolution): {
  ref: string;
  problem: string;
  detail?: string;
} {
  if (resolution.ok) {
    throw new Error('the references were resolved');
  }
  return resolution;
}

describe('resolveSecrets', () => {
  it('resolves env and file sources, stripping the file trailing newline', async () => {
    const envValue = 'env-token-value-0123456789';
    const fileValue = 'file-secret-value-0123456789';
    const path = await scratch.write('secret.txt', `${fileValue}\n`, 0o600);
    const sources = new Map<string, SecretSource>([
      ['token', { env: 'AGENT_TOKEN' }],
      ['bundle', { file: path }],
    ]);

    const result = await resolveSecrets(['secret:token', 'secret:bundle'], {
      sources,
      env: { AGENT_TOKEN: envValue },
      log: createLogSink().log,
    });

    expect(result.ok).toBe(true);
    if (result.ok) {
      expect(result.values.get('secret:token')?.reveal()).toBe(envValue);
      expect(result.values.get('secret:bundle')?.reveal()).toBe(fileValue);
    }
  });

  it('strips a CRLF file ending but keeps the rest of the value', async () => {
    const fileValue = 'crlf-secret-value-0123456789';
    const path = await scratch.write('crlf.txt', `${fileValue}\r\n`, 0o600);

    const result = await resolveSecrets(['secret:bundle'], {
      sources: new Map([['bundle', { file: path }]]),
      env: {},
      log: createLogSink().log,
    });

    expect(result.ok).toBe(true);
    if (result.ok) {
      expect(result.values.get('secret:bundle')?.reveal()).toBe(fileValue);
    }
  });

  it('reads only the environment variables its sources name', async () => {
    const reads: string[] = [];
    const env = new Proxy<Record<string, string | undefined>>(
      { NAMED_TOKEN: 'named-token-value-0123456789', UNNAMED_TOKEN: 'unnamed-token-value' },
      {
        get(target, property, receiver) {
          if (typeof property === 'string') {
            reads.push(property);
          }
          return Reflect.get(target, property, receiver) as string | undefined;
        },
      },
    );

    const result = await resolveSecrets(['secret:token'], {
      sources: new Map<string, SecretSource>([['token', { env: 'NAMED_TOKEN' }]]),
      env,
      log: createLogSink().log,
    });

    expect(result.ok).toBe(true);
    expect(reads).toEqual(['NAMED_TOKEN']);
    expect(reads).not.toContain('UNNAMED_TOKEN');
  });

  it('refuses a reference that is not configured', async () => {
    const result = await resolveSecrets(['secret:unknown', 'plain'], {
      sources: new Map([['token', { env: 'AGENT_TOKEN' }]]),
      env: { AGENT_TOKEN: 'token-value-0123456789' },
      log: createLogSink().log,
    });

    expect(failureOf(result)).toEqual({
      ok: false,
      ref: 'secret:unknown',
      problem: 'not_configured',
    });
    const unprefixed = await resolveSecrets(['plain'], {
      sources: new Map(),
      env: {},
      log: createLogSink().log,
    });
    expect(failureOf(unprefixed)).toEqual({ ok: false, ref: 'plain', problem: 'not_configured' });
  });

  it('refuses an unset or empty environment variable', async () => {
    const sources = new Map<string, SecretSource>([['token', { env: 'AGENT_TOKEN' }]]);
    for (const env of [{}, { AGENT_TOKEN: '' }]) {
      const result = await resolveSecrets(['secret:token'], {
        sources,
        env,
        log: createLogSink().log,
      });

      expect(failureOf(result)).toEqual({ ok: false, ref: 'secret:token', problem: 'env_unset' });
    }
    const control = await resolveSecrets(['secret:token'], {
      sources,
      env: { AGENT_TOKEN: 'token-value-0123456789' },
      log: createLogSink().log,
    });
    expect(control.ok).toBe(true);
  });

  it('refuses a value shorter than eight characters, trimmed', async () => {
    const sources = new Map<string, SecretSource>([['token', { env: 'AGENT_TOKEN' }]]);
    for (const value of ['short', '   abc   ', '1234567']) {
      const result = await resolveSecrets(['secret:token'], {
        sources,
        env: { AGENT_TOKEN: value },
        log: createLogSink().log,
      });

      expect(failureOf(result)).toEqual({ ok: false, ref: 'secret:token', problem: 'too_short' });
    }
    const atLimit = await resolveSecrets(['secret:token'], {
      sources,
      env: { AGENT_TOKEN: '12345678' },
      log: createLogSink().log,
    });
    expect(atLimit.ok).toBe(true);
  });

  it('refuses a secret file others can read, with its path and mode and no content', async () => {
    const content = 'refused-file-secret-sentinel';
    const path = await scratch.write('readable.txt', content, 0o644);

    const result = await resolveSecrets(['secret:bundle'], {
      sources: new Map([['bundle', { file: path }]]),
      env: {},
      log: createLogSink().log,
    });

    const failure = failureOf(result);
    expect(failure.ref).toBe('secret:bundle');
    expect(failure.problem).toBe('file_refused');
    expect(failure.detail).toContain(path);
    expect(failure.detail).toContain('0644');
    expect(failure.detail).not.toContain(content);

    // Positive control: the same content in an owner-only file resolves.
    const goodPath = await scratch.write('owner-only.txt', content, 0o600);
    const good = await resolveSecrets(['secret:bundle'], {
      sources: new Map([['bundle', { file: goodPath }]]),
      env: {},
      log: createLogSink().log,
    });
    expect(good.ok).toBe(true);
  });
});

describe('SecretValue', () => {
  const value = 'very-secret-value-0123456789';

  it('masks the value in every implicit rendering', () => {
    const secret = new SecretValue(value);

    expect(secret.toString()).toBe(redacted);
    expect(String(secret)).toBe(redacted);
    // The template literal converts its substitution with ToString, which must hit the mask.
    const viaTemplate = (value: unknown): string => `${value as string}`;
    expect(viaTemplate(secret)).toBe(redacted);
    expect(JSON.stringify(secret)).toBe(JSON.stringify(redacted));
    expect(JSON.stringify({ secret })).toBe(`{"secret":"${redacted}"}`);
    expect(inspect(secret)).toBe(redacted);
    expect(inspect({ secret })).not.toContain(value);
  });

  it('reveals the value only through reveal', () => {
    const secret = new SecretValue(value);

    expect(secret.reveal()).toBe(value);
    expect(secret.toString()).not.toContain(value);
  });
});

describe('resolved secret redaction', () => {
  it('redacts raw, base64 and URL-encoded forms of a resolved value', async () => {
    const value = 's3cr3t+with/special=chars&more';
    const sources = new Map<string, SecretSource>([['token', { env: 'AGENT_TOKEN' }]]);
    const resolved = await resolveSecrets(['secret:token'], {
      sources,
      env: { AGENT_TOKEN: value },
      log: createLogSink().log,
    });
    if (!resolved.ok) {
      throw new Error('the secret must resolve');
    }
    const revealed = resolved.values.get('secret:token')?.reveal() ?? '';
    expect(revealed).toBe(value);

    const base64 = Buffer.from(value, 'utf8').toString('base64');
    const urlEncoded = encodeURIComponent(value);
    const outputs = [
      redact(`raw ${value} tail`),
      redact(`b64 ${base64} tail`),
      redact(`url ${urlEncoded} tail`),
    ];

    for (const output of outputs) {
      expect(output).toContain(redacted);
      expect(output).not.toContain(value);
      expect(output).not.toContain(base64);
      expect(output).not.toContain(urlEncoded);
    }
    // Positive control: text without the secret passes through unchanged.
    expect(redact('nothing secret here')).toBe('nothing secret here');
  });
});
