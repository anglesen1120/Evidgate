// Proofs of `evidgate-agent run` against real containers and a fake API: what one job delivers,
// and what is left when a signal or a lost lease stops it.
import { randomBytes } from 'node:crypto';
import { EventEmitter } from 'node:events';
import { existsSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { configYaml, identityId, validJobSpec } from './agentFixture.testing.js';
import { ecKey } from './agentKeys.testing.js';
import { createFakeServer } from './collect/collect.testing.js';
import {
  createDeliveryServerDouble,
  type DeliveryFault,
  type DeliveryServerDouble,
} from './delivery/deliveryServer.testing.js';
import { openDouble, type FakeApi } from './fakeApi.testing.js';
import { runIdOf } from './jobspec.js';
import { run } from './run.js';
import { agentLabel } from './sandbox/containerArgs.js';
import {
  createWorld,
  labelled,
  playwrightDigest,
  playwrightVersion,
  runCleanups,
  type ProofWorld,
} from './sandbox/containerProof.testing.js';
import { startSandbox } from './sandbox/start.js';

// Never skipped here: the `vitest-containers` stage of verify.sh decides whether this file runs.
const slow = { timeout: 600_000 };
const jobWaitMs = 300_000;

/** The routes of one job: the agent routes of `api`, and recorded delivery and upload fakes. */
function router(api: FakeApi, jobId: string, namespace: string, eventFaults: DeliveryFault[]) {
  const uploads = createFakeServer();
  const putBytes: Buffer[] = [];
  let delivery: DeliveryServerDouble | undefined;
  const deliveryDouble = (): DeliveryServerDouble => {
    if (delivery === undefined) {
      const lease = api.lease(jobId);
      delivery = createDeliveryServerDouble({
        runId: runIdOf(namespace) ?? '',
        claim: {
          jobId,
          leaseId: lease?.leaseId ?? '',
          epoch: lease?.epoch ?? 0,
          expiresAt: '',
          heartbeatMs: 0,
          spec: {},
          producerId: 'shard-1',
          shard: 1,
          manifestHash: `sha256:${'a'.repeat(64)}`,
          disabledKinds: [],
          attemptOffset: 0,
        },
      });
      delivery.script('events', ...eventFaults);
    }
    return delivery;
  };
  const route: typeof fetch = async (input, init) => {
    const url = new URL(input instanceof Request ? input.url : input);
    if (url.pathname.startsWith('/v1/artifacts/') || url.pathname.startsWith('/put/')) {
      const request = new Request(input, init);
      if (request.method === 'PUT') {
        putBytes.push(Buffer.from(await request.clone().arrayBuffer()));
      }
      return uploads.fetch(request);
    }
    if (/^\/v1\/runs\/[^/]+\/(?:events|finalize)$/.test(url.pathname)) {
      const request = new Request(input, init);
      request.headers.set('authorization', 'Bearer tk-0');
      return deliveryDouble().fetch(request);
    }
    return api.fetch(input, init);
  };
  return { route, uploads, putBytes, delivery: deliveryDouble };
}

describe('evidgate-agent run in real containers', () => {
  let directory: string;
  let world: ProofWorld;
  let api: FakeApi;
  let configPath: string;
  const cleanups: (() => unknown)[] = [];

  beforeAll(async () => {
    if (process.platform !== 'linux') throw new Error('the container proofs need a Linux host');
    directory = mkdtempSync(join(tmpdir(), 's809-proof-'));
    cleanups.push(() => {
      rmSync(directory, { recursive: true, force: true });
    });
    world = await createWorld(directory);
    cleanups.push(() => {
      world.close();
    });
    const key = ecKey('P-256');
    api = await openDouble({ identityId, publicKey: key.publicKey });
    cleanups.push(() => api.close());
    configPath = writeConfig(directory, world, api.url, key.pem);
  }, 900_000);

  afterAll(async () => {
    await runCleanups(cleanups);
  }, 300_000);

  /** Queues a job that runs `spec` and starts `evidgate-agent run` against it. */
  function start(spec: string, eventFaults: DeliveryFault[] = []) {
    const namespace = `run-${randomBytes(16).toString('hex')}`;
    const jobId = api.enqueue(jobSpec(world, namespace, spec));
    const fakes = router(api, jobId, namespace, eventFaults);
    const signals = new EventEmitter();
    const output: string[] = [];
    const exit = run({
      configPath,
      env: { ...process.env, PROOF_REPO_TOKEN: world.token, PROOF_JOB_TOKEN: world.jobToken },
      stdout: (text) => output.push(text),
      stderr: (text) => output.push(text),
      signals,
      fetch: fakes.route,
      openSandbox: (options) =>
        startSandbox({
          ...options,
          config: world.config,
          agentId: world.agentId,
          lookup: world.lookup,
        }),
    });
    const stop = (): void => {
      signals.emit('SIGTERM', 'SIGTERM');
    };
    // A test that failed leaves its agent running; the second signal aborts its job.
    cleanups.push(async () => {
      stop();
      stop();
      await exit;
    });
    return { jobId, fakes, output, exit, stop };
  }

  const beats = (jobId: string): unknown[] =>
    api
      .heartbeats()
      .filter((entry) => entry.path.includes(jobId))
      .map((entry) => entry.body);

  function expectNothingLeft(jobId: string): void {
    const left = labelled(`${agentLabel}=${world.agentId}`);
    const workspace = join(world.config.workspaceRoot, jobId);
    console.log(
      `job ${jobId}: containers, networks, volumes by label = ${JSON.stringify(left)}; ` +
        `workspace exists = ${String(existsSync(workspace))}`,
    );
    expect(left).toBe('');
    expect(existsSync(workspace)).toBe(false);
  }

  it('run_OneSigtermWhileAJobRuns_DeliversTheFailureAndItsScreenshot', slow, async () => {
    const job = start('evidence.spec.js');
    await expect.poll(() => api.lease(job.jobId), { timeout: jobWaitMs }).toBeDefined();
    job.stop();

    expect(await job.exit).toBe(0);

    const delivery = job.fakes.delivery();
    const asked = job.fakes.uploads.calls.filter((call) => call.url.endsWith('/upload-url'));
    console.log(job.output.join(''));
    console.log(
      `uploads=${JSON.stringify(asked.map((call) => call.json))} ` +
        `finalize=${JSON.stringify(delivery.finalizes.map((call) => call.body))} ` +
        `heartbeats=${JSON.stringify(beats(job.jobId).at(-1))}`,
    );
    expect(delivery.violations).toEqual([]);
    expect(api.violations).toEqual([]);
    expect(asked.map((call) => call.json)).toEqual([
      expect.objectContaining({ kind: 'screenshot', sensitivity: 'sensitive' }),
    ]);
    expect(job.fakes.putBytes.map((bytes) => bytes.subarray(1, 4).toString())).toEqual(['PNG']);
    const completed = job.fakes.uploads.calls.find((call) => call.url.endsWith('/complete'));
    const artifactId = completed?.url.split('/').at(-2) ?? 'no upload completed';
    expect(JSON.stringify(delivery.events)).toContain(artifactId);
    expect(delivery.finalizes).toHaveLength(1);
    expect(delivery.finalizes[0]?.body).not.toHaveProperty('stopped_by');
    expect(beats(job.jobId).at(-1)).toMatchObject({ status: 'finished', reason: 'tests_failed' });
    expectNothingLeft(job.jobId);
  });

  it('run_SecondSigterm_AbortsTheJobAndSendsNothing', slow, async () => {
    const job = start('busy.spec.js');
    const spool = join(world.config.workspaceRoot, 'spool', job.jobId);
    await expect
      .poll(() => existsSync(spool) && readdirSync(spool).includes('started'), {
        timeout: jobWaitMs,
      })
      .toBe(true);
    job.stop();
    job.stop();

    expect(await job.exit).toBe(0);

    console.log(job.output.join(''));
    expect(job.fakes.delivery().requests).toEqual([]);
    expect(job.fakes.uploads.calls).toEqual([]);
    expect(beats(job.jobId)).not.toContainEqual(expect.objectContaining({ status: 'finished' }));
    expectNothingLeft(job.jobId);
  });

  it('run_StaleLeaseOnEvents_SendsNothingMore', slow, async () => {
    const claimsBefore = api.claims().length;
    const job = start('basic.spec.js', [{ kind: 'status', status: 409 }]);
    // The job is over once the agent asks for the next one.
    await expect
      .poll(() => job.fakes.delivery().requests.length > 0, { timeout: jobWaitMs })
      .toBe(true);
    await expect
      .poll(() => api.claims().length, { timeout: jobWaitMs })
      .toBeGreaterThan(claimsBefore + 1);
    job.stop();

    expect(await job.exit).toBe(0);

    const delivery = job.fakes.delivery();
    console.log(job.output.join(''));
    console.log(
      `delivery requests=${JSON.stringify(delivery.requests.map((r) => [r.route, r.reply]))}`,
    );
    expect(delivery.requests.map((request) => [request.route, request.reply])).toEqual([
      ['events', 409],
    ]);
    expect(beats(job.jobId)).not.toContainEqual(expect.objectContaining({ status: 'finished' }));
    expectNothingLeft(job.jobId);
  });
});

function writeConfig(directory: string, world: ProofWorld, apiUrl: string, pem: string): string {
  const keyFile = join(directory, 'enrolment-key.pem');
  writeFileSync(keyFile, pem, { mode: 0o600 });
  const path = join(directory, 'evidgate-agent.yaml');
  const base = configYaml({
    apiUrl,
    keyFile,
    secrets: { repo: 'PROOF_REPO_TOKEN', 'api.token': 'PROOF_JOB_TOKEN' },
  });
  // The sandbox the proof starts is the world's; this section only has to be a valid one.
  const sandbox = [
    'sandbox:',
    '  runtime: docker',
    `  workspace_root: ${JSON.stringify(world.config.workspaceRoot)}`,
    'engines:',
    '  playwright:',
    '    image: mcr.microsoft.com/playwright',
    'repositories:',
    `  - url: ${JSON.stringify(world.repositoryUrl)}`,
    '    secret: repo',
    'registry:',
    '  url: https://registry.npmjs.org',
    'egress:',
    '  allow: []',
    '',
  ];
  writeFileSync(path, base + sandbox.join('\n'), { mode: 0o600 });
  return path;
}

function jobSpec(world: ProofWorld, namespace: string, spec: string): Record<string, unknown> {
  return {
    ...validJobSpec({ secretRefs: ['secret:api.token'] }),
    run_namespace: namespace,
    repo: world.repositoryUrl,
    commit: world.commits.main,
    engine: { family: 'playwright', version: playwrightVersion, image_digest: playwrightDigest },
    execution_timeout_s: 600,
    limits: { memory_mb: 2048, wall_clock_s: 300 },
    artifact_policy: {
      allow_paths: ['test-results'],
      max_bytes: 1_048_576,
      kinds: ['screenshot'],
      default_sensitivity: 'normal',
    },
    prepare: [{ operation: 'install_dependencies', params: {} }],
    execute: [{ operation: 'run_tests', params: { selectors: [spec] } }],
  };
}
