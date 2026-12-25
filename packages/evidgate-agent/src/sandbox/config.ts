// The `sandbox` section of `evidgate-agent.yaml`: which runtime runs a job, which image each engine
// uses, where repositories and the registry live and which hosts the proxy may reach. Unknown keys
// and unsafe values are refused with a pointer to where they appeared.
import { isAbsolute, resolve } from 'node:path';

import { invalid, members, required } from '../config.js';
import type {
  Endpoint,
  RegistryEntry,
  RepositoryEntry,
  RuntimeName,
  SandboxConfig,
} from './types.js';
import { repositoryUrl } from './repositoryUrl.js';

/** The proxy image pinned by digest; a tag could be replaced under the agent's feet. */
export const defaultProxyImage =
  'ubuntu/squid@sha256:70dc38bde1704c88ec1d8c1e05a915f88ea0530236468b53b19942aafa264698';
export const defaultRegistryUrl = 'https://registry.npmjs.org';
export const defaultRepositoryUsername = 'x-access-token';

/** Bounds every numeric setting and list of the sandbox section must stay inside. */
export const sandboxBounds = Object.freeze({
  pids: { min: 64, max: 32768, fallback: 1024 },
  workspaceMb: { min: 64, max: 1_048_576, fallback: 10240 },
  cpus: { min: 1, max: 64, fallback: 2 },
  memoryMb: { min: 256, max: 1_048_576, fallback: 8192 },
  repositories: 64,
  egress: 256,
});

export interface Range {
  readonly min: number;
  readonly max: number;
  readonly fallback: number;
}

interface ParsedUrl {
  /** Normalised like a job's `repo`, which it is compared with. */
  readonly url: string;
  readonly host: string;
  readonly port: number;
}

const sandboxKeys = [
  'runtime',
  'workspace_root',
  'proxy_image',
  'pids',
  'workspace_mb',
  'cpus',
  'memory_mb',
];
const repositoryKeys = ['url', 'secret', 'username', 'private', 'ca_file'];
const registryKeys = ['url', 'private', 'ca_file'];
const endpointKeys = ['host', 'port', 'private'];
const sandboxDependents = ['engines', 'repositories', 'registry', 'egress'] as const;

const imageNamePattern =
  /^(?:[a-z0-9]+(?:[._-][a-z0-9]+)*(?::\d+)?\/)?(?:[a-z0-9]+(?:[._-][a-z0-9]+)*\/)*[a-z0-9]+(?:[._-][a-z0-9]+)*$/;
const digestPattern = /^sha256:[0-9a-f]{64}$/;
const ipv4Pattern =
  /^(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}$/;
const labelPattern = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/;
const controlPattern = /[\u0000-\u001f\u007f]/;

/**
 * Reads the `sandbox` section and the four sections that only make sense beside it. Returns
 * `undefined` when the file has no sandbox configuration at all.
 */
export function parseSandbox(
  root: ReadonlyMap<string, unknown>,
  secretNames: ReadonlySet<string>,
  baseDirectory: string,
): SandboxConfig | undefined {
  const value = root.get('sandbox');
  if (value === undefined || value === null) {
    for (const name of sandboxDependents) {
      if (root.has(name)) {
        throw invalid(`${name} needs sandbox`);
      }
    }
    if (value === null) {
      throw invalid('sandbox must be a mapping');
    }
    return undefined;
  }
  const sandbox = members(value, 'sandbox', sandboxKeys);
  return Object.freeze({
    runtime: runtimeName(required(sandbox, 'runtime')),
    workspaceRoot: workspaceRoot(required(sandbox, 'workspace_root')),
    proxyImage: proxyImage(optionalString(sandbox, 'proxy_image', 'sandbox') ?? defaultProxyImage),
    engines: engineImages(root.get('engines')),
    repositories: repositories(root.get('repositories'), secretNames, baseDirectory),
    registry: registry(root.get('registry'), baseDirectory),
    egress: egress(root.get('egress')),
    limits: Object.freeze({
      pids: boundedInteger(sandbox.get('pids'), 'sandbox.pids', sandboxBounds.pids),
      workspaceMb: boundedInteger(
        sandbox.get('workspace_mb'),
        'sandbox.workspace_mb',
        sandboxBounds.workspaceMb,
      ),
      cpus: boundedInteger(sandbox.get('cpus'), 'sandbox.cpus', sandboxBounds.cpus),
      memoryMb: boundedInteger(
        sandbox.get('memory_mb'),
        'sandbox.memory_mb',
        sandboxBounds.memoryMb,
      ),
    }),
  });
}

function runtimeName(value: string): RuntimeName {
  if (value !== 'docker' && value !== 'podman') {
    throw invalid('sandbox.runtime must be docker or podman');
  }
  return value;
}

function workspaceRoot(value: string): string {
  if (!isAbsolute(value) || controlPattern.test(value) || value.includes(',')) {
    throw invalid('sandbox.workspace_root must be an absolute path without a comma');
  }
  const segments = value.split('/');
  if (segments.includes('..')) {
    throw invalid('sandbox.workspace_root must not contain ".."');
  }
  const normalized = resolve(value);
  if (normalized === '/') {
    throw invalid('sandbox.workspace_root must not be the filesystem root');
  }
  return normalized;
}

/** Refuses a tag or digest: `name` is the image only, with a registry port allowed. */
function engineImages(value: unknown): ReadonlyMap<string, string> {
  if (value === undefined || value === null) {
    throw invalid('engines is required with sandbox');
  }
  const engines = members(value, 'engines', ['playwright']);
  const playwright = members(engines.get('playwright'), 'engines.playwright', ['image']);
  const image = playwright.get('image');
  if (typeof image !== 'string' || image.length === 0) {
    throw invalid('engines.playwright.image must be a non-empty string');
  }
  return new Map([['playwright', imageName(image, 'engines.playwright.image')]]);
}

function proxyImage(value: string): string {
  const at = value.indexOf('@');
  if (at < 0 || !digestPattern.test(value.slice(at + 1))) {
    throw invalid('sandbox.proxy_image must be an image name pinned by @sha256 digest');
  }
  const name = imageName(value.slice(0, at), 'sandbox.proxy_image');
  return `${name}${value.slice(at)}`;
}

function imageName(value: string, where: string): string {
  if (
    value.length > 255 ||
    value.length === 0 ||
    controlPattern.test(value) ||
    !imageNamePattern.test(value)
  ) {
    throw invalid(`${where} must be an image name without a tag or digest`);
  }
  return value;
}

function repositories(
  value: unknown,
  secretNames: ReadonlySet<string>,
  baseDirectory: string,
): ReadonlyMap<string, RepositoryEntry> {
  const entries = new Map<string, RepositoryEntry>();
  if (value === undefined) {
    return entries;
  }
  if (!Array.isArray(value)) {
    throw invalid('repositories must be a list');
  }
  if (value.length > sandboxBounds.repositories) {
    throw invalid(`repositories may hold at most ${sandboxBounds.repositories} entries`);
  }
  value.forEach((entry, index) => {
    const where = `repositories[${index}]`;
    const item = repositoryEntry(entry, where, secretNames, baseDirectory);
    if (entries.has(item.url)) {
      throw invalid(`${where}.url duplicates an earlier repository`);
    }
    entries.set(item.url, item);
  });
  return entries;
}

function repositoryEntry(
  value: unknown,
  where: string,
  secretNames: ReadonlySet<string>,
  baseDirectory: string,
): RepositoryEntry {
  const entry = members(value, where, repositoryKeys);
  const parsed = parseHttpsUrl(required(entry, 'url'), `${where}.url`);
  const secret = optionalString(entry, 'secret', where);
  if (secret !== undefined && !secretNames.has(secret)) {
    throw invalid(`${where}.secret must name a configured secret`);
  }
  const username = optionalString(entry, 'username', where) ?? defaultRepositoryUsername;
  if (username.length === 0 || username.includes(':') || controlPattern.test(username)) {
    throw invalid(`${where}.username must not be empty, contain ":" or control characters`);
  }
  const caFile = optionalString(entry, 'ca_file', where);
  return Object.freeze({
    url: parsed.url,
    host: parsed.host,
    port: parsed.port,
    private: optionalBoolean(entry, 'private', where),
    ...(secret === undefined ? {} : { secret }),
    username,
    ...(caFile === undefined ? {} : { caFile: resolve(baseDirectory, caFile) }),
  });
}

function registry(value: unknown, baseDirectory: string): RegistryEntry {
  if (value === undefined) {
    const parsed = parseHttpsUrl(defaultRegistryUrl, 'registry.url');
    return Object.freeze({ ...parsed, private: false });
  }
  const entry = members(value, 'registry', registryKeys);
  const parsed = parseHttpsUrl(
    optionalString(entry, 'url', 'registry') ?? defaultRegistryUrl,
    'registry.url',
  );
  const caFile = optionalString(entry, 'ca_file', 'registry');
  return Object.freeze({
    ...parsed,
    private: optionalBoolean(entry, 'private', 'registry'),
    ...(caFile === undefined ? {} : { caFile: resolve(baseDirectory, caFile) }),
  });
}

function egress(value: unknown): readonly Endpoint[] {
  if (value === undefined) {
    return Object.freeze([]);
  }
  const section = members(value, 'egress', ['allow']);
  const allow = section.get('allow');
  if (allow === undefined) {
    throw invalid('egress needs allow');
  }
  if (!Array.isArray(allow)) {
    throw invalid('egress.allow must be a list');
  }
  if (allow.length > sandboxBounds.egress) {
    throw invalid(`egress.allow may hold at most ${sandboxBounds.egress} entries`);
  }
  return Object.freeze(allow.map((entry, index) => endpoint(entry, `egress.allow[${index}]`)));
}

function endpoint(value: unknown, where: string): Endpoint {
  const entry = members(value, where, endpointKeys);
  const rawHost = entry.get('host');
  const host = typeof rawHost === 'string' && rawHost.length > 0 ? allowedHost(rawHost) : undefined;
  if (host === undefined) {
    throw invalid(
      `${where}.host must be a host name or an IPv4 address without scheme or wildcard`,
    );
  }
  const port = entry.get('port');
  if (typeof port !== 'number' || !Number.isInteger(port) || port < 1 || port > 65535) {
    throw invalid(`${where}.port must be an integer from 1 to 65535`);
  }
  return Object.freeze({ host, port, private: optionalBoolean(entry, 'private', where) });
}

/** A lower-case host name or IPv4 literal; anything a config file could not hold is refused. */
function allowedHost(value: string): string | undefined {
  const host = value.toLowerCase();
  if (host.length === 0 || host.length > 253 || !/^[a-z0-9.-]+$/.test(host)) {
    return undefined;
  }
  if (host.includes('..') || host.startsWith('.') || host.endsWith('.')) {
    return undefined;
  }
  if (/^[0-9.]+$/.test(host)) {
    return ipv4Pattern.test(host) ? host : undefined;
  }
  return host.split('.').every((label) => labelPattern.test(label)) ? host : undefined;
}

function parseHttpsUrl(raw: string, where: string): ParsedUrl {
  if (
    raw.length === 0 ||
    raw !== raw.trim() ||
    /\s/.test(raw) ||
    controlPattern.test(raw) ||
    raw.includes('?') ||
    raw.includes('#')
  ) {
    throw invalid(`${where} must be an https URL without a query or fragment`);
  }
  let url: URL;
  try {
    url = new URL(raw);
  } catch {
    throw invalid(`${where} is not a URL`);
  }
  if (url.protocol !== 'https:') {
    throw invalid(`${where} must use https`);
  }
  if (url.username.length > 0 || url.password.length > 0) {
    throw invalid(`${where} must not carry user information`);
  }
  const host = allowedHost(url.hostname);
  if (host === undefined) {
    throw invalid(`${where} host must be a host name or an IPv4 address`);
  }
  const port = url.port.length === 0 ? 443 : Number(url.port);
  if (!Number.isInteger(port) || port < 1 || port > 65535) {
    throw invalid(`${where} has an invalid port`);
  }
  return { url: repositoryUrl(raw), host, port };
}

function optionalString(
  values: ReadonlyMap<string, unknown>,
  key: string,
  where: string,
): string | undefined {
  const value = values.get(key);
  if (value === undefined) {
    return undefined;
  }
  if (typeof value !== 'string' || value.length === 0) {
    throw invalid(`${where}.${key} must be a non-empty string`);
  }
  return value;
}

function optionalBoolean(
  values: ReadonlyMap<string, unknown>,
  key: string,
  where: string,
): boolean {
  const value = values.get(key);
  if (value === undefined) {
    return false;
  }
  if (typeof value !== 'boolean') {
    throw invalid(`${where}.${key} must be true or false`);
  }
  return value;
}

export function boundedInteger(value: unknown, where: string, range: Range): number {
  if (value === undefined) {
    return range.fallback;
  }
  if (
    typeof value !== 'number' ||
    !Number.isInteger(value) ||
    value < range.min ||
    value > range.max
  ) {
    throw invalid(`${where} must be an integer from ${range.min} to ${range.max}`);
  }
  return value;
}
