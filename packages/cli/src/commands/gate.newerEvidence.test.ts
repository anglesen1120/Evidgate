// A verdict older than the run's newest evidence is never the gate's answer: it is waited out
// like a pending run and can never end as a pass.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { devStubFetch } from './devExchange.testing.js';
import {
  cacheDirs,
  capture,
  decided,
  devEnv,
  evaluated,
  gateArgv,
  invoke,
  pending,
  runId,
} from './gate.kit.testing.js';

describe('gate with newer evidence than its decision', () => {
  const dirs = cacheDirs();

  beforeEach(() => {
    resetSecrets();
  });

  afterEach(async () => {
    await dirs.reset();
  });

  const stalePass = evaluated({
    decision: 'PASS',
    evidence_revision: 1,
    newer_evidence_revision: 2,
    url: 'https://app.example.test/r',
  });

  it('exits 2 and prints no verdict for an outdated PASS', async () => {
    const env = await devEnv(dirs);
    const stub = devStubFetch(() => decided(stalePass));
    const out = capture();

    const { code } = await invoke(gateArgv(['--run', runId]), env, out, stub.fetchImpl);

    expect(code).toBe(2);
    expect(out.stdout.join('')).toBe('');
    expect(out.stderr.join('')).toBe(
      `evidgate: gate: run ${runId} has no decision yet (pending): evidence revision 2 is not evaluated yet\n`,
    );
  });

  it('keeps waiting and takes the result of the newer evidence', async () => {
    const env = await devEnv(dirs);
    const after = evaluated({ decision: 'FAIL', evidence_revision: 2 });
    const stub = devStubFetch((_request, index) => decided(index === 0 ? stalePass : after));
    const out = capture();

    const { code } = await invoke(
      gateArgv(['--run', runId, '--wait', '10s']),
      env,
      out,
      stub.fetchImpl,
    );

    expect(code).toBe(1);
    expect(stub.calls).toHaveLength(2);
    expect(out.stdout.join('')).toBe(`gate: FAIL (run ${runId})\n`);
  });

  it('exits 2 when the wait ends on an outdated FAIL, with the pending --json shape', async () => {
    const env = await devEnv(dirs);
    const stale = evaluated({ decision: 'FAIL', newer_evidence_revision: 3 });
    const stub = devStubFetch(() => decided(stale));
    const out = capture();

    const { code } = await invoke(
      gateArgv(['--run', runId, '--wait', '2s', '--json']),
      env,
      out,
      stub.fetchImpl,
    );

    expect(code).toBe(2);
    expect(JSON.parse(out.stdout.join(''))).toEqual({
      decision: null,
      completeness: null,
      evaluation_id: null,
      mode: null,
      url: null,
      status: 'pending',
      evidence_revision: null,
      outcome: null,
      missing: null,
      reasons: null,
      policy_hash: null,
      manifest_hash: null,
      evaluator_version: null,
      newer_evidence_revision: 3,
    });
  });

  it('leaves the --json line of a server without the member unchanged', async () => {
    const env = await devEnv(dirs);
    const stub = devStubFetch(() => decided(evaluated({ decision: 'PASS' })));
    const out = capture();

    const { code } = await invoke(gateArgv(['--run', runId, '--json']), env, out, stub.fetchImpl);

    expect(code).toBe(0);
    expect(out.stdout.join('')).not.toContain('newer_evidence_revision');
  });

  it.each([
    ['a string', evaluated({ decision: 'PASS', newer_evidence_revision: '2' })],
    ['zero', evaluated({ decision: 'PASS', newer_evidence_revision: 0 })],
    ['a pending body', pending({ newer_evidence_revision: 2 })],
  ])('refuses the member as %s', async (_name, body) => {
    const env = await devEnv(dirs);
    const stub = devStubFetch(() => decided(body));
    const out = capture();

    const { code } = await invoke(gateArgv(['--run', runId]), env, out, stub.fetchImpl);

    expect(code).toBe(3);
    expect(out.stdout.join('')).toBe('');
  });
});
