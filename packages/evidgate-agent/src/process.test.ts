import { spawn, type ChildProcess } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { describe, expect, it } from 'vitest';

import {
  configYaml,
  eventually,
  identityId,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import { ecKey } from './agentKeys.testing.js';
import { isRecord } from './claim.js';
import { openDouble, type FakeApi, type RecordedRequest } from './fakeApi.testing.js';

const binPath = fileURLToPath(new URL('../dist/bin.js', import.meta.url));
const indexUrl = pathToFileURL(fileURLToPath(new URL('../dist/index.js', import.meta.url))).href;

interface Finished {
  readonly code: number | null;
  readonly signal: NodeJS.Signals | null;
  readonly stdout: string;
  readonly stderr: string;
}

interface RunningNode {
  readonly child: ChildProcess;
  readonly finished: Promise<Finished>;
}

function startNode(args: readonly string[], env: NodeJS.ProcessEnv = process.env): RunningNode {
  const child = spawn(process.execPath, [...args], { env, stdio: ['ignore', 'pipe', 'pipe'] });
  let stdout = '';
  let stderr = '';
  child.stdout?.on('data', (chunk: Buffer) => {
    stdout += chunk.toString('utf8');
  });
  child.stderr?.on('data', (chunk: Buffer) => {
    stderr += chunk.toString('utf8');
  });
  const finished = new Promise<Finished>((resolve, reject) => {
    child.on('error', reject);
    child.on('close', (code, signal) => resolve({ code, signal, stdout, stderr }));
  });
  return { child, finished };
}

function runNode(args: readonly string[], env?: NodeJS.ProcessEnv): Promise<Finished> {
  return startNode(args, env).finished;
}

function bodyOf(entry: RecordedRequest | undefined): Record<string, unknown> {
  return isRecord(entry?.body) ? entry.body : {};
}

function withoutEnv(name: string): NodeJS.ProcessEnv {
  const env = { ...process.env };
  delete env[name];
  return env;
}

const childScript = `
import { writeFileSync } from 'node:fs';
import { createLog, loadConfig, runAgentProcess } from ${JSON.stringify(indexUrl)};

const [configPath, markerPath] = process.argv.slice(2);
const config = await loadConfig(configPath);
process.exitCode = await runAgentProcess({
  config,
  env: process.env,
  log: createLog((line) => process.stderr.write(line)),
  runner: async (job) => {
    writeFileSync(markerPath, job.jobId + ' ' + job.epoch + '\\n');
    if (!job.signal.aborted) {
      await new Promise((resolve) => job.signal.addEventListener('abort', () => resolve(), { once: true }));
    }
  },
});
`;

const drainScript = `
import { existsSync, watch, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';
import { createLog, loadConfig, runAgentProcess } from ${JSON.stringify(indexUrl)};

const [configPath, markerPath, releasePath] = process.argv.slice(2);
const config = await loadConfig(configPath);
process.exitCode = await runAgentProcess({
  config,
  env: process.env,
  log: createLog((line) => process.stderr.write(line)),
  runner: async (job) => {
    writeFileSync(markerPath, job.jobId + ' ' + job.epoch + '\\n');
    await new Promise((resolve) => {
      if (existsSync(releasePath)) {
        resolve(undefined);
        return;
      }
      const watcher = watch(dirname(releasePath), () => {
        if (existsSync(releasePath)) {
          watcher.close();
          resolve(undefined);
        }
      });
    });
    return { reason: 'completed' };
  },
});
`;

describe('the agent command and process', () => {
  const world: AgentDouble = useAgentDouble();

  async function withDouble(run: (other: FakeApi) => Promise<void>): Promise<void> {
    const other = await openDouble({ identityId, publicKey: world.key.publicKey });
    try {
      await run(other);
    } finally {
      await other.close();
    }
  }

  it('signs in once and claims nothing when check passes', { timeout: 20_000 }, async () => {
    await withDouble(async (other) => {
      const configPath = await world.scratch.write(
        'agent.yaml',
        configYaml({
          apiUrl: other.url,
          keyFile: await world.keyFile(),
          secrets: { DEPLOY_TOKEN: 'DEPLOY_TOKEN_VALUE' },
        }),
      );
      const finished = await runNode([binPath, 'check', '--config', configPath], {
        ...process.env,
        DEPLOY_TOKEN_VALUE: 'configured-secret-value-1f3c',
      });
      expect(finished.code).toBe(0);
      expect(finished.signal).toBeNull();
      expect(finished.stdout).toContain('1 secret(s) resolved');
      expect(other.tokens()).toHaveLength(1);
      expect(other.claims()).toHaveLength(0);
      expect(other.heartbeats()).toHaveLength(0);
    });
  });

  it(
    'exits 3 when check uses an enrolment key the service does not hold',
    { timeout: 20_000 },
    async () => {
      await withDouble(async (other) => {
        const wrongKey = await world.keyFile('wrong-key.pem', ecKey('P-256').pem);
        const configPath = await world.scratch.write(
          'agent.yaml',
          configYaml({ apiUrl: other.url, keyFile: wrongKey }),
        );
        const finished = await runNode([binPath, 'check', '--config', configPath]);
        expect(finished.code).toBe(3);
        expect(finished.stderr).toContain('evidgate: error sign_in_refused');
        expect(other.tokens()).toHaveLength(1);
        expect(other.claims()).toHaveLength(0);
      });
    },
  );

  it('exits 3 when check cannot resolve a configured secret', { timeout: 20_000 }, async () => {
    await withDouble(async (other) => {
      const configPath = await world.scratch.write(
        'agent.yaml',
        configYaml({
          apiUrl: other.url,
          keyFile: await world.keyFile(),
          secrets: { DEPLOY_TOKEN: 'DEPLOY_TOKEN_VALUE' },
        }),
      );
      const finished = await runNode(
        [binPath, 'check', '--config', configPath],
        withoutEnv('DEPLOY_TOKEN_VALUE'),
      );
      expect(finished.code).toBe(3);
      expect(finished.stderr).toContain('secret:DEPLOY_TOKEN cannot be resolved (env_unset)');
      expect(other.tokens()).toHaveLength(1);
      expect(other.claims()).toHaveLength(0);
    });
  });

  it('exits 3 when check reads a configuration it refuses', { timeout: 20_000 }, async () => {
    await withDouble(async (other) => {
      const configPath = await world.scratch.write(
        'agent.yaml',
        `api_url: ${JSON.stringify(other.url)}\nidentity_id: ${identityId}\nkey_file: key.pem\nunknown: true\n`,
      );
      const finished = await runNode([binPath, 'check', '--config', configPath]);
      expect(finished.code).toBe(3);
      expect(finished.stderr).toContain('evidgate: error invalid_config');
      expect(other.requests).toHaveLength(0);
    });
  });

  it(
    'drains a running job on one SIGTERM, claims no new job and reports it finished',
    { timeout: 30_000 },
    async () => {
      await withDouble(async (other) => {
        const configPath = await world.scratch.write(
          'drain.yaml',
          configYaml({ apiUrl: other.url, keyFile: await world.keyFile() }),
        );
        const markerPath = join(world.scratch.path(), 'drain-marker.txt');
        const releasePath = join(world.scratch.path(), 'drain-release.txt');
        const scriptPath = await world.scratch.write('drain-process.mjs', drainScript);
        other.enqueue(validJobSpec());
        other.enqueue(validJobSpec());
        const node = startNode([scriptPath, configPath, markerPath, releasePath]);
        try {
          await eventually(() => existsSync(markerPath), 'the runner marker', 10_000);
          await eventually(
            () => other.heartbeats().some((beat) => bodyOf(beat)['status'] === 'running'),
            'an accepted running heartbeat',
            10_000,
          );
          const marker = readFileSync(markerPath, 'utf8').trim().split(' ');
          expect(marker[1]).toBe('1');
          node.child.kill('SIGTERM');
          // Real signal delivery: wait for the child's event loop to handle the first signal.
          await delay(100);
          expect(node.child.exitCode).toBeNull();
          expect(other.claims()).toHaveLength(1);
          expect(other.heartbeats().some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(
            false,
          );
          await world.scratch.write('drain-release.txt', 'go');
          const finished = await node.finished;
          expect(finished.code).toBe(0);
          expect(finished.signal).toBeNull();
          expect(other.claims()).toHaveLength(1);
          const done = other.heartbeats().filter((beat) => bodyOf(beat)['status'] === 'finished');
          expect(done).toHaveLength(1);
          expect(bodyOf(done[0])['reason']).toBe('completed');
          expect(other.lease(marker[0] ?? '')?.finished).toBe(true);
        } finally {
          if (node.child.exitCode === null && node.child.signalCode === null) {
            node.child.kill('SIGKILL');
          }
        }
      });
    },
  );

  it(
    'aborts a running job on two SIGTERMs with exit code 0 and no finished heartbeat',
    { timeout: 30_000 },
    async () => {
      await withDouble(async (other) => {
        const configPath = await world.scratch.write(
          'agent.yaml',
          configYaml({ apiUrl: other.url, keyFile: await world.keyFile() }),
        );
        const markerPath = join(world.scratch.path(), 'job-marker.txt');
        const scriptPath = await world.scratch.write('agent-process.mjs', childScript);
        other.enqueue(validJobSpec());
        const node = startNode([scriptPath, configPath, markerPath]);
        try {
          await eventually(() => existsSync(markerPath), 'the runner marker', 10_000);
          await eventually(
            () => other.heartbeats().some((beat) => bodyOf(beat)['status'] === 'running'),
            'an accepted running heartbeat',
            10_000,
          );
          const marker = readFileSync(markerPath, 'utf8').trim().split(' ');
          expect(marker[1]).toBe('1');
          expect(other.lease(marker[0] ?? '')?.epoch).toBe(1);
          const sentAt = performance.now();
          node.child.kill('SIGTERM');
          // Real signals are not queued; let the first be handled before sending the second.
          await delay(100);
          node.child.kill('SIGTERM');
          const finished = await node.finished;
          const elapsed = Math.round(performance.now() - sentAt);
          console.info(`agent process exited ${elapsed} ms after SIGTERM`);
          expect(finished.code).toBe(0);
          expect(finished.signal).toBeNull();
          expect(elapsed).toBeLessThan(5_000);
          const beats = other.heartbeats();
          expect(beats.some((beat) => bodyOf(beat)['status'] === 'finished')).toBe(false);
          expect(other.lease(marker[0] ?? '')?.finished).toBe(false);
          expect(other.claims().length).toBeGreaterThanOrEqual(1);
        } finally {
          if (node.child.exitCode === null && node.child.signalCode === null) {
            node.child.kill('SIGKILL');
          }
        }
      });
    },
  );
});
