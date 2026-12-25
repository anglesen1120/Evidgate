// The build identity of `evidgate runs create`: `--commit` and the repeatable `--component
// <name>=<digest>` (contracts/cli.md §9 "Build identity"). Both come from flags only, and every
// refusal is a `usage` error that names the flag and never echoes the value, so a mistyped
// digest or sha pasted from a log never lands in the CI output.
import type { RunRefRequest } from '@evidgate/sdk';

import { usageError } from './eventsSendErrors.js';
import { flagValue } from './eventsSendArgs.js';
import type { ParsedValues } from './index.js';

/** 40 hex for a SHA-1 repository, 64 for a SHA-256 one (openapi `RunRefRequest.head_sha`). */
const commitPattern = /^[0-9a-f]{40}([0-9a-f]{24})?$/;
/** The release component name form. */
const componentNamePattern = /^[a-z0-9][a-z0-9_-]{0,63}$/;
/** A component digest: `sha256:` + 64 lowercase hex. */
const componentDigestPattern = /^sha256:[0-9a-f]{64}$/;
const maxComponents = 100;
/** The serialised `components` object may not exceed this many UTF-8 bytes. */
const maxComponentsBytes = 8192;

/** One `--component`: its name and its `sha256:` digest. */
export type ComponentPair = readonly [name: string, digest: string];

/** What `--commit` and `--component` declare; both are absent for an older invocation. */
export interface BuildIdentity {
  readonly commit: string | undefined;
  /** Sorted by name, so flag order changes neither the body nor the key. */
  readonly components: readonly ComponentPair[];
}

/** Reads and validates both flags; any refusal is raised before any token work. */
export function readBuildIdentity(values: ParsedValues): BuildIdentity {
  const commit = flagValue(values, 'commit');
  if (commit !== undefined && !commitPattern.test(commit)) {
    throw usageError('--commit must be 40 or 64 lowercase hex characters');
  }
  return { commit, components: readComponents(values['component']) };
}

function readComponents(raw: ParsedValues[string]): ComponentPair[] {
  if (raw === undefined) {
    return [];
  }
  const entries = Array.isArray(raw) ? raw : [raw];
  if (entries.length > maxComponents) {
    throw usageError(`--component may be given at most ${maxComponents} times`);
  }
  const byName = new Map<string, string>();
  for (const entry of entries) {
    const [name, digest] = splitComponent(entry);
    if (byName.has(name)) {
      throw usageError('--component names must be distinct');
    }
    byName.set(name, digest);
  }
  const pairs = [...byName].sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  if (Buffer.byteLength(JSON.stringify(Object.fromEntries(pairs)), 'utf8') > maxComponentsBytes) {
    throw usageError(`the --component set may not exceed ${maxComponentsBytes} bytes of JSON`);
  }
  return pairs;
}

function splitComponent(entry: string | boolean | undefined): ComponentPair {
  const separator = typeof entry === 'string' ? entry.indexOf('=') : -1;
  if (typeof entry !== 'string' || separator < 0) {
    throw usageError('--component must be <name>=sha256:<64 lowercase hex>');
  }
  const name = entry.slice(0, separator);
  const digest = entry.slice(separator + 1);
  if (!componentNamePattern.test(name)) {
    throw usageError('--component name must match ^[a-z0-9][a-z0-9_-]{0,63}$');
  }
  if (!componentDigestPattern.test(digest)) {
    throw usageError('--component digest must be sha256:<64 lowercase hex>');
  }
  return [name, digest];
}

/** `ref` for the body: the `--ci-ref` members with `head_sha`, or `head_sha` alone. */
export function withHeadSha(
  ref: RunRefRequest | undefined,
  commit: string | undefined,
): RunRefRequest | undefined {
  return commit === undefined ? ref : { ...ref, head_sha: commit };
}

/** The `components` body member; absent without `--component`. */
export function componentsBody(
  components: readonly ComponentPair[],
): Record<string, string> | undefined {
  return components.length === 0 ? undefined : Object.fromEntries(components);
}
