// Nothing that fails lint may reach the disk or the server, whatever made it fail.
import { mkdtemp, readdir, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { CliError } from '../errors.js';

import { runGenerate, type GenerateRunInput } from './runGenerate.js';
import {
  projectId,
  caseId,
  annotationId,
  baseUrl,
  spies,
  depsFor,
  type Spies,
} from './runGenerate.testing.js';

import type * as Emitter from './emitter.js';
import type * as Validator from '@evidgate/healing-validator';

// Lets one test stand in for the emitter or the lint; both are the real ones otherwise.
const overrides = vi.hoisted(
  (): { emit?: (() => string) | undefined; lint?: (() => never) | undefined } => ({}),
);
vi.mock('./emitter.js', async (importOriginal) => {
  const real = await importOriginal<typeof Emitter>();
  return {
    ...real,
    emitScriptBody: (input: Emitter.EmitInput) => overrides.emit?.() ?? real.emitScriptBody(input),
  };
});
vi.mock('@evidgate/healing-validator', async (importOriginal) => {
  const real = await importOriginal<typeof Validator>();
  return {
    ...real,
    lintScript: (source: string) => overrides.lint?.() ?? real.lintScript(source),
  };
});

describe('runGenerate lint gate', () => {
  let outDir: string;

  beforeEach(async () => {
    outDir = await mkdtemp(join(tmpdir(), 'evidgate-generate-lint-'));
  });

  afterEach(async () => {
    delete overrides.emit;
    delete overrides.lint;
    await rm(outDir, { recursive: true, force: true });
  });

  const input = (): GenerateRunInput => ({
    projectId,
    caseId,
    environmentKey: 'staging',
    outDir,
    cwd: '/work',
  });

  async function refusal(state: Spies): Promise<CliError> {
    const error = await runGenerate(input(), depsFor(state)).then(
      () => undefined,
      (cause: unknown) => cause,
    );
    if (!(error instanceof CliError)) throw new Error('expected a CliError');
    return error;
  }

  it('AcceptedScript_Written_HasTheBytesTheEmitterAndHeaderProduce', async () => {
    const state = spies();
    const result = await runGenerate(input(), depsFor(state));

    const content = await readFile(join(outDir, `${result.scriptId}.spec.ts`), 'utf8');
    expect(content).toBe(
      [
        `// evidgate.script: ${result.scriptId}`,
        "import { expect, test } from '@playwright/test';",
        '',
        `test.use({ baseURL: "${baseUrl}/" });`,
        '',
        'test("Save settings", { annotation: { type: "evidgate.id", description: ' +
          `"${annotationId}" } }, async ({ page }) => {`,
        '  await test.step("Open the home page", async () => {',
        `    await page.goto("${baseUrl}/");`,
        '  });',
        '  await test.step("Click Save", async () => {',
        '    throw new Error("evidgate: step 2 is unbound (no_candidate)");',
        '  });',
        '});',
        '',
      ].join('\n'),
    );
  });

  it('ScriptFailingLint_Generated_IsNeitherWrittenNorRegisteredAndNamesIdsOnly', async () => {
    const state = spies();
    const broken = [
      "import { expect, test } from '@playwright/test';",
      '',
      `test.use({ baseURL: "${baseUrl}/" });`,
      '',
      'test("secret-title-sentinel", async ({ page }) => {',
      '  await test.step("secret-step-sentinel", async () => {',
      '    await page.locator("//secret-xpath-sentinel").click({ force: true });',
      '  });',
      '});',
      '',
    ].join('\n');
    overrides.emit = () => broken;

    const error = await refusal(state);

    expect(error.code).toBe('locator_policy_violation');
    expect(await readdir(outDir)).toEqual([]);
    expect(state.registrations).toEqual([]);
    expect(error.details ?? []).toContain(
      'rule=force_true reason=force_true line=8 column=59 step=1',
    );
    for (const line of error.details ?? []) {
      expect(line).toMatch(/^rule=[a-z_]+ reason=[a-z_]+ line=\d+ column=\d+( step=\d+)?$/);
    }
    expect(`${error.message} ${(error.details ?? []).join(' ')}`).not.toContain('sentinel');
  });

  it('LintThatThrows_IsARefusalAndWritesNothing', async () => {
    const state = spies();
    overrides.lint = () => {
      throw new Error('secret-lint-sentinel');
    };

    const error = await refusal(state);

    expect(error.code).toBe('locator_policy_violation');
    expect(error.message).not.toContain('sentinel');
    expect(await readdir(outDir)).toEqual([]);
    expect(state.registrations).toEqual([]);
  });

  it('ScriptOverTheSizeCap_IsARefusalAndWritesNothing', async () => {
    const state = spies();
    overrides.emit = () => 'x'.repeat(1024 * 1024 + 1);

    const error = await refusal(state);

    expect(error.details).toEqual(['rule=input_size reason=patch_too_large line=1 column=1']);
    expect(await readdir(outDir)).toEqual([]);
    expect(state.registrations).toEqual([]);
  });
});
