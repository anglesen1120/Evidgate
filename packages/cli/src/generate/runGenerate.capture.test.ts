// How one run uses the context's `capture` object: none means no capture and no upload, the upload
// follows a registered script, and only what bound steps saw is handed over.
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { allowance, fakePage } from './capture.testing.js';
import { runGenerate, type GenerateRunDeps, type GenerateRunInput } from './runGenerate.js';
import {
  boundStep,
  caseId,
  contextBody,
  depsFor,
  projectId,
  spies,
  unboundStep,
  type Spies,
} from './runGenerate.testing.js';
import { uploadEvidence } from './uploadEvidence.js';
import { harness } from './uploadEvidence.testing.js';

/** The recording dependencies, with a binder that lets the run's capture see two steps. */
function capturingDeps(state: Spies): GenerateRunDeps<{ tag: string }> {
  const page = fakePage();
  return {
    ...depsFor(state),
    bindSteps: async (_session, _steps, _caps, capture) => {
      state.calls.push(capture === undefined ? 'bindSteps' : 'bindSteps:capture');
      await capture?.step(page.session, 1);
      page.yaml = '- heading "Unbound page"';
      await capture?.step(page.session, 2);
      return [boundStep, unboundStep];
    },
  };
}

describe('generate run evidence', () => {
  let outDir: string;

  beforeEach(async () => {
    outDir = await mkdtemp(join(tmpdir(), 'evidgate-generate-evidence-'));
  });

  afterEach(async () => {
    await rm(outDir, { recursive: true, force: true });
  });

  const input = (): GenerateRunInput => ({
    projectId,
    caseId,
    environmentKey: 'staging',
    outDir,
    cwd: '/work',
  });

  it('captures_and_uploads_nothing_for_a_context_without_a_capture_object', async () => {
    const state = spies();
    const result = await runGenerate(input(), capturingDeps(state));

    expect(state.calls).toContain('bindSteps');
    expect(state.uploads).toEqual([]);
    expect(result.evidence).toEqual({ stored: 0, skipped: 0, failed: 0, reasons: {} });
  });

  it('uploads_what_bound_steps_saw_under_the_script_after_registering_it', async () => {
    const state = spies();
    state.contextAnswer = () =>
      contextBody({ root: { capture: { ...allowance, max_files: 7, later: true } } });
    const result = await runGenerate(input(), capturingDeps(state));

    expect(state.calls.slice(-3)).toEqual(['bindSteps:capture', 'register', 'uploadEvidence']);
    expect(state.uploads).toHaveLength(1);
    const [upload] = state.uploads;
    expect(upload?.scriptId).toBe(result.scriptId);
    expect(upload?.maxFiles).toBe(7);
    expect(upload?.captured.files.map((file) => file.stepNos)).toEqual([[1]]);
    expect(result.evidence.stored).toBe(1);
  });

  it('uploads_nothing_when_the_registration_fails', async () => {
    const state = spies();
    state.contextAnswer = () => contextBody({ root: { capture: allowance } });
    const refusal = new Error('register refused');
    state.registerAnswer = () => {
      throw refusal;
    };

    await expect(runGenerate(input(), capturingDeps(state))).rejects.toBe(refusal);
    expect(state.uploads).toEqual([]);
  });

  it.each([
    ['a_refusing_store', { put: () => new Response(null, { status: 403 }) }, 1, 'upload_refused'],
    ['an_upload_time_out', { put: () => new Response(null, { status: 503 }) }, 1, 'upload_timeout'],
    ['a_twenty_first_file', {}, 21, 'file_limit'],
    ['a_capture_that_throws', {}, 0, 'capture_unavailable'],
  ] as const)(
    'returns_the_registered_script_and_counts_%s',
    async (_name, stage, states, reason) => {
      const state = spies();
      const store = harness(stage);
      const page = fakePage();
      if (states === 0) page.snapshotError = new Error('PAGE-canary');
      const bound = Array.from({ length: Math.max(states, 1) }, (_, index) => ({
        ...boundStep,
        no: index + 1,
      }));
      state.contextAnswer = () =>
        contextBody({
          case: { steps: bound.map(({ no }) => ({ no, action: 'Click Save', expected: '' })) },
          root: { capture: allowance },
        });
      const result = await runGenerate(input(), {
        ...depsFor(state),
        bindSteps: async (_session, _steps, _caps, capture) => {
          for (const step of bound) {
            page.yaml = `- heading "Page ${'i'.repeat(step.no)}"`;
            await capture?.step(page.session, step.no);
          }
          return bound;
        },
        uploadEvidence: (scriptId, captured, maxFiles) =>
          uploadEvidence({ ...store.target, scriptId }, captured, maxFiles),
      });

      expect(state.registrations).toHaveLength(1);
      expect(result.state).toBe('draft');
      expect(result.evidence.reasons).toEqual({ [reason]: 1 });
      expect(result.evidence.stored).toBe(states === 21 ? 20 : 0);
    },
  );

  it.each([
    ['/capture', 'on'],
    ['/capture/screenshot', { ...allowance, screenshot: 'yes' }],
    ['/capture/max_files', { ...allowance, max_files: 0 }],
  ])('refuses_a_malformed_member_at_%s_before_the_browser', async (path, capture) => {
    const state = spies();
    state.contextAnswer = () => contextBody({ root: { capture } });

    await expect(runGenerate(input(), depsFor(state))).rejects.toThrow(path);
    expect(state.calls).toEqual(['getContext']);
  });
});
