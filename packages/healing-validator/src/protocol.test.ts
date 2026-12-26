import { describe, expect, it, vi } from 'vitest';

import { inStep } from './grammar.testing.js';
import { answerFor, type Answer } from './protocol.js';
import { contentHashOf } from './scriptText.js';
import { judgePatch } from './validate.js';

import type * as Validate from './validate.js';

vi.mock('./validate.js', async (importOriginal) => {
  const real = await importOriginal<typeof Validate>();
  return { ...real, judgePatch: vi.fn(real.judgePatch) };
});

const MARK = 'zqxmarker';
const baseline = inStep(
  `await page.getByRole("button", { name: "Save order", exact: true }).click();`,
);
const patched = baseline.replace('"Save order"', '"Save the order"');

const patch = {
  schema_version: 1,
  base_script_revision: '0198a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b',
  base_content_hash: contentHashOf(baseline),
  step_no: 1,
  old_locator: { strategy: 'role', role: 'button', name: 'Save order', exact: true },
  new_locator: { strategy: 'role', role: 'button', name: 'Save the order', exact: true },
};

const request = {
  request_id: 'req-1',
  spec_version: 2,
  baseline_source: baseline,
  patched_source: patched,
};
const patchRequest = { ...request, patched_source: undefined, patch };

function answerTo(value: unknown): Answer {
  return answerFor({ kind: 'bytes', bytes: Buffer.from(`${JSON.stringify(value)}\n`) });
}

function responseOf(answer: Answer): unknown {
  expect(answer.line.indexOf('\n')).toBe(answer.line.length - 1);
  return JSON.parse(answer.line);
}

describe('answerFor', () => {
  it.each([
    ['AnArray', [request], null],
    ['ANumber', 1, null],
    ['NoRequestId', { ...request, request_id: undefined }, null],
    ['ARequestIdWithOtherCharacters', { ...request, request_id: `${MARK} x` }, null],
    ['ARequestIdOverLength', { ...request, request_id: 'a'.repeat(65) }, null],
    ['AnUnknownMember', { ...request, [MARK]: 1 }, 'req-1'],
    ['AnInheritedName', { ...request, constructor: 1 }, 'req-1'],
    ['AnEarlierSpecVersion', { ...request, spec_version: 1 }, 'req-1'],
    ['ASpecVersionAsText', { ...request, spec_version: '2' }, 'req-1'],
    ['NoBaseline', { ...request, baseline_source: undefined }, 'req-1'],
    ['BothPatchForms', { ...patchRequest, patched_source: patched }, 'req-1'],
    ['NeitherPatchForm', { ...request, patched_source: undefined }, 'req-1'],
    ['APatchedSourceThatIsNotText', { ...request, patched_source: 1 }, 'req-1'],
    ['ANullPatch', { ...request, patched_source: undefined, patch: null }, 'req-1'],
    ['APatchWithAnUnknownMember', { ...patchRequest, patch: { ...patch, [MARK]: 1 } }, 'req-1'],
    ['KnownTestIdsThatAreNotAList', { ...request, known_test_ids: MARK }, 'req-1'],
    ['AnEmptyKnownTestId', { ...request, known_test_ids: [''] }, 'req-1'],
    ['AKnownTestIdOverLength', { ...request, known_test_ids: ['a'.repeat(201)] }, 'req-1'],
    ['TooManyKnownTestIds', { ...request, known_test_ids: Array(201).fill('a') }, 'req-1'],
  ])('%s_Answered_IsRefusedAsInvalidInput', (_name, value, requestId) => {
    const answer = answerTo(value);

    expect(answer.exitCode).toBe(2);
    expect(responseOf(answer)).toEqual({
      request_id: requestId,
      verdict: 'reject',
      reason_code: 'input_invalid',
      reason_spec_version: 2,
      checks: [{ name: 'input_syntax', verdict: 'reject', reason_code: 'input_invalid' }],
      ast_diff_summary: [],
      patched_content_hash: null,
    });
    expect(answer.line).not.toContain(MARK);
  });

  it.each([
    ['too_large', 'patch_too_large'],
    ['timeout', 'input_invalid'],
  ] as const)('ReadEndingAs_%s_IsRefused', (kind, reason) => {
    const answer = answerFor({ kind });

    expect(answer.exitCode).toBe(2);
    expect(responseOf(answer)).toMatchObject({ request_id: null, reason_code: reason });
  });

  it('KnownTestIdsAtTheBounds_Answered_AreJudged', () => {
    const ids = Array<string>(200).fill('\u{1F600}'.repeat(200));

    expect(answerTo({ ...request, known_test_ids: ids }).exitCode).toBe(0);
    expect(vi.mocked(judgePatch)).toHaveBeenLastCalledWith(expect.anything(), patched, ids);
  });

  it.each([
    ['patched source', request],
    ['patch', patchRequest],
  ])('ALocatorRenameAs_%s_IsAccepted', (_name, value) => {
    const answer = answerTo(value);

    expect(answer.exitCode).toBe(0);
    expect(responseOf(answer)).toMatchObject({
      request_id: 'req-1',
      verdict: 'accept',
      patched_content_hash: contentHashOf(patched),
    });
  });

  it('PatchForAnotherBaseline_Answered_IsAJudgedRefusal', () => {
    const answer = answerTo({
      ...patchRequest,
      patch: { ...patch, base_content_hash: contentHashOf('') },
    });

    expect(answer.exitCode).toBe(0);
    expect(responseOf(answer)).toMatchObject({ reason_code: 'base_content_mismatch' });
  });

  it('JudgingThatThrows_Answered_IsRefusedWithoutItsMessage', () => {
    vi.mocked(judgePatch).mockImplementationOnce(() => {
      throw new Error(MARK);
    });

    const answer = answerTo(request);

    expect(answer.exitCode).toBe(0);
    expect(responseOf(answer)).toMatchObject({ verdict: 'reject', reason_code: 'input_invalid' });
    expect(answer.line).not.toContain(MARK);
  });
});
