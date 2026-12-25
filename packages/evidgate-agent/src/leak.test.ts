import { inspect } from 'node:util';

import { CliError } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { runAgent } from './agent.js';
import {
  configYaml,
  eventually,
  heldRunner,
  identityId,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import { check } from './check.js';
import { isRecord } from './claim.js';
import { openDouble, type FakeApi } from './fakeApi.testing.js';
import type { JobRunner } from './runJob.js';

const secretValue = 'secdeploy6c2f9a1e';
const secretEnv = { DEPLOY_TOKEN_VALUE: secretValue };
const secretConfig = { secrets: { DEPLOY_TOKEN: 'DEPLOY_TOKEN_VALUE' } };

function bodyOf(value: unknown): Record<string, unknown> {
  return isRecord(value) ? value : {};
}

/** Every spelling a value can take in text: raw, JSON-escaped, base64, base64url and URL-encoded. */
function formsOf(values: readonly string[]): string[] {
  const forms = new Set<string>();
  for (const value of values) {
    const standard = Buffer.from(value).toString('base64');
    forms.add(value);
    forms.add(JSON.stringify(value).slice(1, -1));
    forms.add(standard);
    forms.add(standard.replace(/=+$/, ''));
    forms.add(standard.replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, ''));
    forms.add(encodeURIComponent(value));
  }
  return [...forms].filter((form) => form.length >= 8);
}

function found(haystack: string, forms: readonly string[]): string[] {
  return forms.filter((form) => haystack.includes(form));
}

function issuedOf(api: FakeApi): string[] {
  const assertions = api.tokens().flatMap((entry) => {
    const assertion = bodyOf(entry.body)['assertion'];
    return typeof assertion === 'string' ? [assertion] : [];
  });
  return [...assertions, ...api.issuedTokens()];
}

function credentialForms(world: AgentDouble): string[] {
  const key = world.key.pem;
  const stripped = key.replace(/-----[^-\n]*-----|\s/g, '');
  return formsOf([key, stripped, secretValue, ...issuedOf(world.api)]);
}

function errorText(error: unknown): string {
  if (!(error instanceof Error)) {
    return String(error);
  }
  const own = JSON.stringify(error, Object.getOwnPropertyNames(error)) ?? '';
  return [error.message, error.stack ?? '', inspect(error, { depth: 6 }), own].join('\n');
}

/** Fails on any spelling of a secret, after proving the same search finds a planted value. */
function expectNoLeak(text: string, forms: readonly string[], planted: string): void {
  expect(found(text, forms)).toEqual([]);
  expect(found(`${text}${planted}`, forms)).toEqual([planted]);
}

function refusalOf(promise: Promise<void>): Promise<unknown> {
  return promise.then(
    () => undefined,
    (error: unknown) => error,
  );
}

/** Waits until the finished report is logged and the poll after it settled, then stops cleanly. */
async function stopAfterJob(
  world: AgentDouble,
  stop: AbortController,
  agent: Promise<void>,
  claimsBefore: number,
): Promise<void> {
  await eventually(
    () => world.log.events().some((event) => event['event'] === 'job_finished'),
    'the finished report to be logged',
  );
  await eventually(() => world.api.claims().length > claimsBefore, 'the poll after the job');
  await eventually(() => !world.api.busy(), 'the double to settle');
  stop.abort();
  await agent;
}

async function runOneJob(world: AgentDouble, configPath: string): Promise<void> {
  const stop = new AbortController();
  const held = heldRunner(world.clock);
  const options = await world.agentOptions(held.runner, stop.signal, configPath, secretEnv);
  world.api.enqueue(validJobSpec({ secretRefs: ['secret:DEPLOY_TOKEN'] }));
  const agent = runAgent(options);
  await eventually(() => held.started(), 'the runner start');
  const claimsBefore = world.api.claims().length;
  held.finish();
  await stopAfterJob(world, stop, agent, claimsBefore);
}

describe('the agent keeping credentials out of its output', () => {
  const world: AgentDouble = useAgentDouble();

  it('never writes a claim refusal that echoes the key, token, assertion or secret value', async () => {
    const configPath = await world.writeConfig('evidgate-agent.yaml', secretConfig);
    await runOneJob(world, configPath);
    const token = world.api.issuedTokens()[0] ?? '';
    const assertion = bodyOf(world.api.tokens()[0]?.body)['assertion'];
    expect(token).toMatch(/^egt_/);
    expect(typeof assertion).toBe('string');
    world.api.scriptClaim({
      kind: 'error',
      status: 403,
      code: secretValue,
      message: `${world.key.pem}\n${String(assertion)}`,
      requestId: token,
    });
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    const options = await world.agentOptions(held.runner, stop.signal, configPath, secretEnv);
    const error = await refusalOf(runAgent(options));
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'forbidden' });
    const forms = credentialForms(world);
    expectNoLeak(world.log.lines.join(''), forms, secretValue);
    expectNoLeak(errorText(error), forms, token);
  });

  it('never writes a heartbeat refusal that echoes the key, token, assertion or secret value', async () => {
    const configPath = await world.writeConfig('evidgate-agent.yaml', secretConfig);
    await runOneJob(world, configPath);
    const token = world.api.issuedTokens()[0] ?? '';
    const assertion = bodyOf(world.api.tokens()[0]?.body)['assertion'];
    world.api.enqueue(validJobSpec({ secretRefs: ['secret:DEPLOY_TOKEN'] }));
    world.api.scriptHeartbeat({
      kind: 'error',
      status: 403,
      code: secretValue,
      message: `${world.key.pem}\n${String(assertion)}`,
      requestId: token,
    });
    const stop = new AbortController();
    const held = heldRunner(world.clock);
    const options = await world.agentOptions(held.runner, stop.signal, configPath, secretEnv);
    const error = await refusalOf(runAgent(options));
    expect(error).toBeInstanceOf(CliError);
    expect(error).toMatchObject({ code: 'forbidden' });
    expect(held.aborted()).toBe(true);
    const forms = credentialForms(world);
    expectNoLeak(world.log.lines.join(''), forms, secretValue);
    expectNoLeak(errorText(error), forms, token);
  });

  it('logs only the failure fact when the runner throws an error carrying the credentials', async () => {
    const configPath = await world.writeConfig('evidgate-agent.yaml', secretConfig);
    world.api.enqueue(validJobSpec({ secretRefs: ['secret:DEPLOY_TOKEN'] }));
    const thrown: Error[] = [];
    const runner: JobRunner = () => {
      const assertion = bodyOf(world.api.tokens().at(-1)?.body)['assertion'];
      const token = world.api.issuedTokens().at(-1) ?? '';
      const failure = new Error(
        `runner failed with ${world.key.pem}\n${String(assertion)}\n${token}\n${secretValue}`,
      );
      thrown.push(failure);
      return Promise.reject(failure);
    };
    const stop = new AbortController();
    const options = await world.agentOptions(runner, stop.signal, configPath, secretEnv);
    const agent = runAgent(options);
    await stopAfterJob(world, stop, agent, 1);
    const forms = credentialForms(world);
    const runnerError = thrown[0]?.message ?? '';
    expect(found(runnerError, forms)).toEqual(expect.arrayContaining([world.key.pem, secretValue]));
    expect(found(runnerError, forms).length).toBeGreaterThanOrEqual(4);
    const events = world.log.events();
    expect(
      events.some((event) => event['event'] === 'job_failed' && event['code'] === 'runner_error'),
    ).toBe(true);
    expect(events.some((event) => event['event'] === 'job_finished')).toBe(true);
    expectNoLeak(world.log.lines.join(''), forms, secretValue);
  });

  it('keeps the credentials out of the check command output on success and on failure', async () => {
    const other = await openDouble({ identityId, publicKey: world.key.publicKey });
    try {
      const keyFile = await world.keyFile();
      const configPath = await world.scratch.write(
        'check.yaml',
        configYaml({ apiUrl: other.url, keyFile, ...secretConfig }),
      );
      const outputs: string[] = [];
      const collect = (text: string): void => {
        outputs.push(text);
      };
      expect(await check({ configPath, env: secretEnv, stdout: collect, stderr: collect })).toBe(0);
      const success = outputs.join('');
      expect(success).toContain('1 secret(s) resolved');
      outputs.length = 0;
      const assertion = bodyOf(other.tokens()[0]?.body)['assertion'];
      const token = other.issuedTokens()[0] ?? '';
      expect(token).toMatch(/^egt_/);
      other.scriptToken({
        kind: 'error',
        status: 503,
        code: secretValue,
        message: `${world.key.pem}\n${String(assertion)}\n${token}`,
      });
      expect(await check({ configPath, env: secretEnv, stdout: collect, stderr: collect })).toBe(3);
      const failure = outputs.join('');
      expect(failure).toContain('the server answered 503');
      expect(other.claims()).toHaveLength(0);
      expect(other.tokens()).toHaveLength(2);
      const forms = formsOf([
        world.key.pem,
        world.key.pem.replace(/-----[^-\n]*-----|\s/g, ''),
        secretValue,
        ...issuedOf(other),
      ]);
      expectNoLeak(success, forms, secretValue);
      expectNoLeak(failure, forms, token);
    } finally {
      await other.close();
    }
  });
});
