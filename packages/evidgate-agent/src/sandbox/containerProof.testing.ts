// The world of the container proofs: a git server container, a second job's network, committed
// fixture projects, and the sandbox configured to use them.
import { execFileSync } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { mkdirSync, readFileSync, readdirSync, symlinkSync, writeFileSync } from 'node:fs';
import { createServer, type Server } from 'node:net';
import { dirname, join } from 'node:path';

import { systemClock } from '../clock.js';
import type { JobPlan } from '../jobspec.js';
import { createLog } from '../log.js';
import { SecretValue } from '../secrets.js';

import { defaultProxyImage } from './config.js';
import {
  lifecycleScripts,
  projectFiles,
  serverScript,
  type ProbeTargets,
} from './containerProofProject.testing.js';
import { defaultLookup, type HostLookup } from './egress.js';
import { hostFacts, type SandboxJob, type SandboxOptions } from './start.js';
import type { RepositoryEntry, SandboxConfig } from './types.js';

export const playwrightImage = 'mcr.microsoft.com/playwright';
export const playwrightDigest =
  'sha256:6e51ecafc37cbc4a35e851b5610767561f89e7f0de7d2e91032b74a24f854199';
export const playwrightVersion = '1.66.1';
const proofImage = `${playwrightImage}@${playwrightDigest}`;

export function docker(...args: readonly string[]): string {
  return execFileSync('docker', [...args], { encoding: 'utf8' }).trim();
}

/** The containers, networks and volumes that carry `label`, as the runtime lists them. */
export function labelled(label: string): string {
  const filter = `label=${label}`;
  return [
    docker('ps', '-a', '-q', '--filter', filter),
    docker('network', 'ls', '-q', '--filter', filter),
    docker('volume', 'ls', '-q', '--filter', filter),
  ]
    .filter((list) => list !== '')
    .join('\n');
}

export interface ProofWorld {
  readonly directory: string;
  readonly agentId: string;
  readonly config: SandboxConfig;
  readonly commits: {
    readonly main: string;
    readonly noLock: string;
    readonly badIntegrity: string;
  };
  readonly repositoryUrl: string;
  readonly token: string;
  readonly jobToken: string;
  readonly canary: string;
  readonly otherJobId: string;
  readonly lines: string[];
  readonly lookup: HostLookup;
  readonly hang: Server;
  readonly hangPort: number;
  /** A file outside every workspace that a link in the project points at. */
  readonly outside: string;
  close(): void;
}

export function options(world: ProofWorld, config = world.config): SandboxOptions {
  const env = { ...process.env, EVIDGATE_PROOF_CANARY: world.canary };
  return {
    config,
    agentId: world.agentId,
    secrets: {
      sources: new Map([['repo', { env: 'PROOF_REPO_TOKEN' }]]),
      env: { PROOF_REPO_TOKEN: world.token },
      log: createLog((line) => world.lines.push(line)),
    },
    facts: hostFacts(env),
    clock: systemClock(),
    log: createLog((line) => world.lines.push(line)),
    lookup: world.lookup,
  };
}

export interface PlanChanges {
  readonly repo?: string;
  readonly commit?: string;
  readonly spec?: string;
  readonly imageDigest?: string;
  readonly version?: string;
  readonly memoryMb?: number;
  readonly wallClockS?: number;
  readonly executionTimeoutS?: number;
  readonly cpuMs?: number;
}

export function plan(world: ProofWorld, changes: PlanChanges = {}): JobPlan {
  const selector = changes.spec ?? 'basic.spec.js';
  return {
    runNamespace: `run-${randomBytes(16).toString('hex')}`,
    sideEffecting: false,
    repo: changes.repo ?? world.repositoryUrl,
    commit: changes.commit ?? world.commits.main,
    suiteRevisionId: randomUUID(),
    appDigest: `sha256:${'0'.repeat(64)}`,
    environmentRevisionId: randomUUID(),
    engine: {
      family: 'playwright',
      version: changes.version ?? playwrightVersion,
      imageDigest: changes.imageDigest ?? playwrightDigest,
    },
    queueTimeoutS: 60,
    executionTimeoutS: changes.executionTimeoutS ?? 600,
    limits: {
      memoryMb: changes.memoryMb ?? 2048,
      wallClockS: changes.wallClockS ?? 300,
      ...(changes.cpuMs === undefined ? {} : { cpuMs: changes.cpuMs }),
    },
    secretRefs: ['secret:api.token'],
    artifactPolicy: { allowPaths: [], maxBytes: 1024, kinds: [], defaultSensitivity: 'normal' },
    operations: [
      { stage: 'prepare', operation: 'install_dependencies', directory: '.' },
      { stage: 'execute', operation: 'run_tests', selectors: [selector] },
    ],
  };
}

export function job(
  world: ProofWorld,
  changes: PlanChanges = {},
  signal: AbortSignal = new AbortController().signal,
): SandboxJob {
  const jobId = randomUUID();
  const spoolDirectory = join(world.directory, 'spool', jobId);
  mkdirSync(spoolDirectory, { recursive: true, mode: 0o700 });
  return {
    jobId,
    plan: plan(world, changes),
    producerId: 'shard-1',
    secrets: new Map([['secret:api.token', new SecretValue(world.jobToken)]]),
    spoolDirectory,
    signal,
  };
}

export function spoolFiles(directory: string): string[] {
  return readdirSync(directory, { recursive: true, encoding: 'utf8' });
}

function pullImages(): void {
  for (const image of [proofImage, defaultProxyImage]) {
    try {
      docker('image', 'inspect', '--format', '{{.Id}}', image);
    } catch {
      docker('pull', '--quiet', image);
    }
  }
}

/** The git and web server, published on the runtime's bridge address only. */
function startServer(directory: string, name: string, proofLabel: string, gateway: string) {
  const token = randomBytes(18).toString('hex');
  const serve = join(directory, 'server');
  const markers = join(directory, 'markers');
  mkdirSync(join(serve, 'repos'), { recursive: true });
  mkdirSync(markers);
  writeFileSync(join(serve, 'server.js'), serverScript);
  const certificate = `req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=git.evidgate.test
    -addext subjectAltName=DNS:git.evidgate.test`.split(/\s+/);
  const files = ['-keyout', join(serve, 'key.pem'), '-out', join(serve, 'cert.pem')];
  execFileSync('openssl', [...certificate, ...files], { stdio: 'ignore' });
  const user = `${String(process.getuid?.())}:${String(process.getgid?.())}`;
  const published = [8443, 8080, 8081].flatMap((port) => ['-p', `${gateway}::${String(port)}`]);
  docker(
    ...['run', '--detach', '--name', name, '--label', proofLabel, '--user', user],
    ...['--env', `REPO_TOKEN=${token}`, '--env', 'HOME=/tmp'],
    ...['--mount', `type=bind,source=${serve},target=/srv,readonly`],
    ...['--mount', `type=bind,source=${markers},target=/markers`],
    // Nothing on the outside network can reach the published ports.
    ...published,
    ...[proofImage, 'node', '/srv/server.js'],
  );
  const port = (inner: number): number =>
    Number(
      docker('port', name, `${String(inner)}/tcp`)
        .split(':')
        .at(-1),
    );
  return { token, serve, gitPort: port(8443), appPort: port(8080), otherPort: port(8081) };
}

/** A container on an internal network of its own, as a second job would have. */
function startNeighbour(prefix: string, proofLabel: string) {
  const network = `${prefix}-other`;
  docker('network', 'create', '--internal', '--label', proofLabel, network);
  const name = `${prefix}-neighbour`;
  docker(
    ...['run', '--detach', '--name', name, '--label', proofLabel, '--network', network],
    ...[proofImage, 'node', '-e'],
    "require('node:http').createServer((q, r) => r.end()).listen(8080)",
  );
  const format = `{{(index .NetworkSettings.Networks "${network}").IPAddress}}`;
  return { network, address: docker('inspect', '--format', format, name) };
}

/** Accepts connections and never answers, on the loopback address. */
async function listenHang(): Promise<{ hang: Server; hangPort: number }> {
  const hang = createServer(() => undefined);
  await new Promise<void>((resolve) => hang.listen(0, '127.0.0.1', resolve));
  const address = hang.address();
  return { hang, hangPort: typeof address === 'object' && address !== null ? address.port : 0 };
}

function sandboxConfig(
  workspaceRoot: string,
  server: ReturnType<typeof startServer>,
  gateway: string,
): SandboxConfig {
  const { gitPort, appPort, serve } = server;
  const entry = (name: string): [string, RepositoryEntry] => {
    const url = `https://git.evidgate.test:${String(gitPort)}/${name}.git`;
    const repository = {
      url,
      host: 'git.evidgate.test',
      port: gitPort,
      private: true,
      secret: 'repo',
      username: 'x-access-token',
      caFile: join(serve, 'cert.pem'),
    };
    return [url, repository];
  };
  return {
    runtime: 'docker',
    workspaceRoot,
    proxyImage: defaultProxyImage,
    engines: new Map([['playwright', playwrightImage]]),
    repositories: new Map([entry('project'), entry('slow')]),
    registry: {
      url: 'https://registry.npmjs.org',
      host: 'registry.npmjs.org',
      port: 443,
      private: false,
    },
    egress: [
      { host: 'app.evidgate.test', port: appPort, private: true },
      { host: 'private.evidgate.test', port: appPort, private: false },
      { host: 'mixed.evidgate.test', port: appPort, private: false },
      // The same server by address: a listed address literal is reached, an unlisted one is not.
      { host: gateway, port: server.otherPort, private: true },
    ],
    limits: { pids: 512, workspaceMb: 2048, memoryMb: 8192, cpus: 2 },
  };
}

/** The test names resolve to the bridge address; one of them also to a public one. */
function proofLookup(gateway: string): HostLookup {
  return async (host) => {
    if (host === 'mixed.evidgate.test') {
      return ['93.184.216.34', gateway];
    }
    return host.endsWith('.evidgate.test') ? [gateway] : defaultLookup(host);
  };
}

/** What the hostile test is pointed at, including files of the agent and of another job. */
function probeTargets(
  directory: string,
  gateway: string,
  server: ReturnType<typeof startServer>,
  otherNetworkAddress: string,
  otherJobId: string,
): ProbeTargets {
  const keyFile = join(directory, 'agent.key');
  writeFileSync(keyFile, randomBytes(32).toString('base64'), { mode: 0o600 });
  return {
    allowedUrl: `http://app.evidgate.test:${String(server.appPort)}/`,
    otherPortUrl: `http://app.evidgate.test:${String(server.otherPort)}/`,
    hostAddress: gateway,
    hostPort: server.appPort,
    listedAddressUrl: `http://${gateway}:${String(server.otherPort)}/`,
    otherNetworkAddress,
    canary: `canary-${randomBytes(12).toString('hex')}`,
    forbiddenPaths: {
      'agent key': keyFile,
      'agent key through init': `/proc/1/root${keyFile}`,
      'other workspace': join(directory, 'workspaces', otherJobId, 'checkout', 'package.json'),
      'docker socket': '/var/run/docker.sock',
      'run docker socket': '/run/docker.sock',
      'podman socket': '/run/podman/podman.sock',
    },
  };
}

/** Removes every container and network with the proofs' label; fine when there are none. */
function removeProofObjects(proofLabel: string): void {
  const containers = docker('ps', '-a', '-q', '--filter', `label=${proofLabel}`);
  if (containers !== '') {
    docker('rm', '-f', '-v', ...containers.split('\n'));
  }
  const networks = docker('network', 'ls', '-q', '--filter', `label=${proofLabel}`);
  if (networks !== '') {
    docker('network', 'rm', ...networks.split('\n'));
  }
}

/**
 * Runs the cleanups newest first. One that fails does not stop the others: the containers of the
 * world must go even when a test left the double or the sandbox in a bad state.
 */
export async function runCleanups(cleanups: readonly (() => unknown)[]): Promise<void> {
  const failed: unknown[] = [];
  for (const cleanup of [...cleanups].reverse()) {
    try {
      await cleanup();
    } catch (error) {
      failed.push(error);
    }
  }
  if (failed.length > 0) throw new AggregateError(failed, 'proof cleanup failed');
}

/** Builds the server, the repositories and the second network. Slow: it may pull images. */
export async function createWorld(directory: string): Promise<ProofWorld> {
  const id = randomBytes(6).toString('hex');
  const proofLabel = `evidgate.proof=${id}`;
  try {
    return await buildWorld(directory, id, proofLabel);
  } catch (error) {
    removeProofObjects(proofLabel);
    throw error;
  }
}

async function buildWorld(directory: string, id: string, proofLabel: string): Promise<ProofWorld> {
  pullImages();
  const format = '{{(index .IPAM.Config 0).Gateway}}';
  const gateway = docker('network', 'inspect', 'bridge', '--format', format);
  const serverName = `evidgate-proof-${id}-server`;
  const server = startServer(directory, serverName, proofLabel, gateway);
  const neighbour = startNeighbour(`evidgate-proof-${id}`, proofLabel);
  const otherJobId = randomUUID();
  const outside = join(directory, 'outside');
  writeFileSync(outside, 'untouched');
  const targets = probeTargets(directory, gateway, server, neighbour.address, otherJobId);
  const commits = buildRepositories(join(server.serve, 'repos'), directory, targets, outside);
  const config = sandboxConfig(join(directory, 'workspaces'), server, gateway);
  // Last, so that nothing after it can fail and leave the listener open.
  const { hang, hangPort } = await listenHang();
  return {
    directory,
    agentId: randomUUID(),
    config,
    commits,
    repositoryUrl: `https://git.evidgate.test:${String(server.gitPort)}/project.git`,
    token: server.token,
    jobToken: randomBytes(18).toString('hex'),
    canary: targets.canary,
    otherJobId,
    lines: [],
    lookup: proofLookup(gateway),
    hang,
    hangPort,
    outside,
    close() {
      hang.close();
      removeProofObjects(proofLabel);
    },
  };
}

/** The lock file of the project, from the entries this repository already pins. */
function lockFile(manifest: object, integrity?: string): string {
  const root = JSON.parse(
    readFileSync(new URL('../../../../package-lock.json', import.meta.url), 'utf8'),
  ) as { packages: Record<string, Record<string, unknown>> };
  const packages: Record<string, unknown> = { '': manifest };
  for (const name of ['@playwright/test', 'playwright', 'playwright-core', 'fsevents']) {
    const key = `node_modules/${name}`;
    const entry = { ...root.packages[key] };
    delete entry['peer'];
    packages[key] = name === 'playwright-core' && integrity ? { ...entry, integrity } : entry;
  }
  return JSON.stringify({ name: 'proof', lockfileVersion: 3, requires: true, packages });
}

function buildRepositories(
  repositories: string,
  directory: string,
  targets: ProbeTargets,
  outside: string,
): ProofWorld['commits'] {
  const source = join(directory, 'source');
  mkdirSync(source);
  const git = (...args: readonly string[]): string =>
    execFileSync(
      'git',
      ['-c', 'user.name=proof', '-c', 'user.email=proof@evidgate.test', ...args],
      { cwd: source, encoding: 'utf8' },
    ).trim();
  git('init', '-q', '-b', 'main');
  const manifest = {
    name: 'proof',
    version: '1.0.0',
    devDependencies: { '@playwright/test': playwrightVersion },
  };
  const files = {
    ...projectFiles(targets),
    'package.json': JSON.stringify({ ...manifest, scripts: lifecycleScripts }),
    'package-lock.json': lockFile(manifest),
  };
  for (const [name, content] of Object.entries(files)) {
    mkdirSync(dirname(join(source, name)), { recursive: true });
    writeFileSync(join(source, name), content);
  }
  symlinkSync(outside, join(source, 'outside-link'));
  symlinkSync(dirname(outside), join(source, 'outside-directory'));
  const commit = (message: string): string => {
    git('add', '-A');
    git('commit', '-q', '-m', message);
    return git('rev-parse', 'HEAD');
  };
  const main = commit('project');
  writeFileSync(
    join(source, 'package-lock.json'),
    lockFile(manifest, `sha512-${randomBytes(64).toString('base64')}`),
  );
  const badIntegrity = commit('wrong integrity');
  execFileSync('rm', [join(source, 'package-lock.json')]);
  const noLock = commit('no lock file');
  const bare = join(repositories, 'project.git');
  execFileSync('git', ['clone', '-q', '--bare', source, bare]);
  execFileSync('git', ['-C', bare, 'config', 'uploadpack.allowReachableSHA1InWant', 'true']);
  return { main, noLock, badIntegrity };
}
