// The check a job document passes before anything runs is the contract's own schema over its
// canonical form, then a frozen plan of typed operations with no command line anywhere.
import { readdirSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { canonicalizeJson } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { checkJobSpec, type JobPlan } from './jobspec.js';

interface Verdict {
  readonly schema: string;
  readonly valid: boolean;
  readonly errors?: readonly { index?: number | null; path: string; reason: string }[];
}

const vectorsDirectory = join(
  dirname(fileURLToPath(import.meta.url)),
  '../../../fixtures/contracts/vectors/jobspec.v1',
);

function readJson<T>(name: string): T {
  return JSON.parse(readFileSync(join(vectorsDirectory, name), 'utf8')) as T;
}

const vectorNames = readdirSync(vectorsDirectory)
  .filter((name) => name.endsWith('.json') && !name.endsWith('.verdict.json'))
  .sort();

function errorSet(
  errors: readonly { index?: number | null; path: string; reason: string }[],
): string[] {
  return errors
    .map((error) => JSON.stringify([error.index ?? null, error.path, error.reason]))
    .sort();
}

// A valid document with its execute phase replaced by one carrying `selectors`.
function baseDocument(): Record<string, unknown> {
  const document = readJson<Record<string, unknown>>('acc-02-full-every-optional-present.json');
  return document;
}

interface ExecuteEntry {
  params: { selectors: string[] };
}

function selectorList(document: Record<string, unknown>): string[] {
  const execute = document['execute'] as ExecuteEntry[];
  const first = execute[0];
  if (first === undefined) {
    throw new Error('the base document needs an execute phase');
  }
  return first.params.selectors;
}

function baseWithoutSelectors(): Record<string, unknown> {
  const document = baseDocument();
  selectorList(document).length = 0;
  return document;
}

// A valid document whose canonical form is exactly `targetBytes` long, give or take nothing.
function documentOfCanonicalBytes(targetBytes: number): Record<string, unknown> {
  const document = baseWithoutSelectors();
  const selectors = selectorList(document);

  const measure = (): number => Buffer.byteLength(canonicalizeJson(document), 'utf8');
  // Fill with full-length selectors until the next would overshoot, then one exactly-sized tail.
  for (let index = 0; measure() + 515 <= targetBytes && selectors.length < 255; index += 1) {
    selectors.push(`s${index}_${'a'.repeat(512 - `s${index}_`.length)}`);
  }
  const remaining = targetBytes - measure();
  if (remaining > 3) {
    const length = remaining - 3;
    selectors.push(`t${'b'.repeat(length - 1)}`);
  }
  expect(measure()).toBe(targetBytes);
  return document;
}

describe('checkJobSpec against the committed vectors', () => {
  it('covers accepted and refused vectors', () => {
    expect(vectorNames.length).toBeGreaterThan(100);
    expect(vectorNames.some((name) => name.startsWith('acc-'))).toBe(true);
    expect(vectorNames.some((name) => name.startsWith('rej-'))).toBe(true);
  });

  it.each(vectorNames)('%s reports its written verdict', (name) => {
    const document = readJson<unknown>(name);
    const verdict = readJson<Verdict>(name.replace(/\.json$/, '.verdict.json'));

    const result = checkJobSpec(document);

    expect(result.ok).toBe(verdict.valid);
    if (!result.ok) {
      expect(errorSet(result.errors)).toEqual(errorSet(verdict.errors ?? []));
    }
  });
});

describe('checkJobSpec limits', () => {
  it('accepts a canonical document just under or exactly at 64 KiB', () => {
    for (const bytes of [65535, 65536]) {
      const result = checkJobSpec(documentOfCanonicalBytes(bytes));

      expect(result.ok).toBe(true);
    }
  });

  it('refuses a canonical document one byte over 64 KiB as too large', () => {
    const result = checkJobSpec(documentOfCanonicalBytes(65537));

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.errors).toContainEqual({
        index: null,
        path: '',
        reason: 'body_too_large',
      });
    }
  });

  it('refuses a value nested ten thousand levels without crashing', () => {
    let nested: unknown = 'leaf';
    for (let depth = 0; depth < 10000; depth += 1) {
      nested = { child: nested };
    }
    const document = { ...baseDocument(), nested };
    // Positive control: the same document without the nested value is accepted.
    expect(checkJobSpec(baseDocument()).ok).toBe(true);

    let result: ReturnType<typeof checkJobSpec> | undefined;
    expect(() => {
      result = checkJobSpec(document);
    }).not.toThrow();
    expect(result?.ok).toBe(false);
  });

  it('refuses a schema_version other than 1', () => {
    const document = { ...baseDocument(), schema_version: 2 };

    const result = checkJobSpec(document);

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.errors).toEqual(
        expect.arrayContaining([expect.objectContaining({ path: '/schema_version' })]),
      );
    }
  });

  it('refuses an own __proto__ key built by JSON.parse', () => {
    const text = JSON.stringify(baseDocument());
    const document: unknown = JSON.parse(text.replace(/^\{/, '{"__proto__":{"polluted":true},'));

    const result = checkJobSpec(document);

    // Positive control: the same document without the own key is accepted.
    expect(checkJobSpec(baseDocument()).ok).toBe(true);
    expect(Object.prototype).not.toHaveProperty('polluted');
    expect(result.ok).toBe(false);
  });

  it('refuses an own constructor key built by JSON.parse', () => {
    const text = JSON.stringify(baseDocument());
    const document: unknown = JSON.parse(text.replace(/^\{/, '{"constructor":{"prototype":{}},'));

    const result = checkJobSpec(document);

    expect(checkJobSpec(baseDocument()).ok).toBe(true);
    expect(result.ok).toBe(false);
  });

  it('refuses an unknown member that the schema does not list', () => {
    const withExtra = { ...baseDocument(), not_a_spec_member: true };

    const result = checkJobSpec(withExtra);

    expect(checkJobSpec(baseDocument()).ok).toBe(true);
    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.errors).toEqual(
        expect.arrayContaining([expect.objectContaining({ path: '/not_a_spec_member' })]),
      );
    }
  });
});

const forbiddenKeyShape = /command|cmd|script|shell|argv|entrypoint|executable/i;

function objectKeys(value: unknown, into: string[] = []): string[] {
  if (typeof value !== 'object' || value === null) {
    return into;
  }
  for (const [key, child] of Object.entries(value)) {
    into.push(key);
    objectKeys(child, into);
  }
  return into;
}

function assertDeepFrozen(value: unknown): void {
  if (typeof value !== 'object' || value === null) {
    return;
  }
  expect(Object.isFrozen(value)).toBe(true);
  for (const child of Object.values(value)) {
    assertDeepFrozen(child);
  }
}

describe('checkJobSpec accepted plan', () => {
  const document = readJson<Record<string, unknown>>('acc-02-full-every-optional-present.json');
  const result = checkJobSpec(document);

  it('accepts the full vector and returns a deep-frozen plan', () => {
    expect(result.ok).toBe(true);
    if (!result.ok) {
      return;
    }
    assertDeepFrozen(result.plan);
    expect(Object.isFrozen(result.plan.operations)).toBe(true);
    expect(Object.isFrozen(result.plan.limits)).toBe(true);
    expect(result.plan.secretRefs.every((ref) => ref.startsWith('secret:'))).toBe(true);
  });

  it('orders operations prepare, execute, collect, cleanup with typed params', () => {
    if (!result.ok) {
      throw new Error('the full vector must be accepted');
    }
    const plan: JobPlan = result.plan;
    expect(plan.operations.map((operation) => operation.stage)).toEqual([
      'prepare',
      'execute',
      'collect',
      'cleanup',
    ]);
    expect(plan.operations.map((operation) => operation.operation)).toEqual([
      'install_dependencies',
      'run_tests',
      'collect_artifacts',
      'remove_run_data',
    ]);
    const [prepare, execute, collect, cleanup] = plan.operations;
    expect(prepare).toEqual({
      stage: 'prepare',
      operation: 'install_dependencies',
      directory: expect.any(String) as unknown,
    });
    expect(execute).toMatchObject({ stage: 'execute', operation: 'run_tests' });
    if (execute?.stage === 'execute') {
      expect(execute.selectors.length).toBeGreaterThan(0);
      expect(execute.selectors.every((selector) => typeof selector === 'string')).toBe(true);
    }
    expect(collect).toEqual({ stage: 'collect', operation: 'collect_artifacts' });
    expect(cleanup).toEqual({ stage: 'cleanup', operation: 'remove_run_data' });
  });

  it('carries no command-shaped key anywhere in the plan', () => {
    if (!result.ok) {
      throw new Error('the full vector must be accepted');
    }
    const keys = objectKeys(result.plan);
    expect(keys.length).toBeGreaterThan(10);
    expect(keys.filter((key) => forbiddenKeyShape.test(key))).toEqual([]);
    // Positive control: the walker does see such a key when one is present.
    expect(
      objectKeys({ nested: [{ command: 'rm -rf /' }] }).filter((key) =>
        forbiddenKeyShape.test(key),
      ),
    ).toEqual(['command']);
  });

  it('does not change when the input is mutated after the check', () => {
    if (!result.ok) {
      throw new Error('the full vector must be accepted');
    }
    const mutable = { ...baseDocument() };
    const accepted = checkJobSpec(mutable);
    if (!accepted.ok) {
      throw new Error('the full vector must be accepted');
    }
    const snapshot = JSON.stringify(accepted.plan);
    selectorList(mutable).push('mutated.test.ts');
    mutable['repo'] = 'https://example.invalid/mutated';
    mutable['schema_version'] = 2;

    expect(JSON.stringify(accepted.plan)).toBe(snapshot);
    expect(accepted.plan.repo).not.toBe(mutable['repo']);
    expect(accepted.plan.operations).toHaveLength(4);
  });
});
