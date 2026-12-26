// Every script the emitter can print must pass the lint, or `generate` would refuse its own
// output. The texts here come from the real emitter and the real header, never hand-written.
import { lintScript } from '@evidgate/healing-validator';
import { describe, expect, it } from 'vitest';

import { emitScriptBody, type EmitInput } from './emitter.js';
import { deriveScriptIdentity } from './scriptId.js';
import type { BoundStep, Locator, Operation, StepReason } from './types.js';

const baseUrl = 'https://staging.example.test/app/';

/** Text that would end a literal, open a comment or add a statement if it were not escaped. */
const hostile = [
  '',
  '"); test.skip(); ("',
  "'; await page.evaluate(() => 1); '",
  '`${process.env.HOME}`',
  '*/ /* // eslint-disable',
  '// evidgate.script: 00000000-0000-8000-8000-000000000000',
  'line one\nline two\r\nline three',
  'back\\slash \\u0022 \\',
  'sep\u2028arator\u2029s \u202e\u200b\ufeff',
  'nul\u0000 bell\u0007 lone\ud800 surrogate',
  '</script> xpath=//a >> nth=1 force: true .catch(',
];

const targets: readonly Locator[] = [
  { strategy: 'role', value: 'button', name: 'Settings' },
  { strategy: 'label', value: 'Display name' },
  { strategy: 'testid', value: 'save-button' },
  { strategy: 'text', value: 'Welcome back' },
  { strategy: 'css', value: '#save' },
  { strategy: 'css', value: 'form.profile input[name="nickname"]' },
];

function operationsOn(target: Locator): Operation[] {
  return [
    { op: 'click', target },
    { op: 'check', target },
    { op: 'uncheck', target },
    { op: 'hover', target },
    { op: 'fill', target, value: 'Ada' },
    { op: 'select', target, value: 'vi' },
    { op: 'expectVisible', target },
    { op: 'expectHidden', target },
    { op: 'expectValue', target, value: 'Ada' },
  ];
}

function scriptFor(input: EmitInput): string {
  return deriveScriptIdentity({
    orgId: '00000000-0000-7000-8000-000000000009',
    projectId: '00000000-0000-7000-8000-000000000001',
    caseId: '0198a000-0000-7000-8000-000000000002',
    caseVersionNo: 1,
    environmentKey: 'staging',
    environmentRevisionHash: `sha256:${'a'.repeat(64)}`,
    body: emitScriptBody(input),
  }).content;
}

function expectAccepted(input: EmitInput): void {
  const result = lintScript(scriptFor(input));
  expect(result.findings).toEqual([]);
  expect(result.verdict).toBe('accept');
}

function bound(no: number, operations: readonly Operation[], title = 'Step'): BoundStep {
  return { no, title, state: 'bound', operations };
}

describe('lint of emitted scripts', () => {
  it('EveryOperationOnEveryLocatorKind_Linted_IsAccepted', () => {
    const steps = targets.map((target, index) => bound(index + 1, operationsOn(target)));
    expectAccepted({ title: 'Case', baseUrl, steps });
  });

  it('NavigationAndUrlAssertion_Linted_IsAccepted', () => {
    const steps = [
      bound(1, [
        { op: 'goto', path: '' },
        { op: 'goto', path: '/settings?tab=profile#name' },
        { op: 'expectUrl', path: '/settings' },
        { op: 'expectUrl', path: '' },
      ]),
    ];
    expectAccepted({ title: 'Case', baseUrl, steps });
  });

  it.each<StepReason>([
    'ambiguous_match',
    'no_candidate',
    'element_not_reached',
    'origin_refused',
    'model_unmapped',
    'pre_check_failed',
    'capture_unavailable',
  ])('UnboundStepWithReason_%s_IsAccepted', (reason) => {
    const steps: BoundStep[] = [{ no: 1, title: 'Lost', state: 'unbound', reason, operations: [] }];
    expectAccepted({ title: 'Case', baseUrl, steps });
  });

  it.each([0, 1.5, 1_000_000_000])('UnboundStepNumbered%s_Emitted_IsRefusedNotPrinted', (no) => {
    const steps: BoundStep[] = [
      { no, title: 'Lost', state: 'unbound', reason: 'no_candidate', operations: [] },
    ];
    expect(() => emitScriptBody({ title: 'Case', baseUrl, steps })).toThrow(
      'a step carried an invalid number',
    );
  });

  it.each<StepReason>(['navigation_only', 'data_setup', 'assertion_on_absence'])(
    'NotApplicableStepWithReason_%s_IsAccepted',
    (reason) => {
      const steps: BoundStep[] = [
        { no: 1, title: 'Skip me', state: 'not_applicable', reason, operations: [] },
        {
          no: 2,
          title: 'Go',
          state: 'not_applicable',
          reason,
          operations: [{ op: 'goto', path: '/x' }],
        },
      ];
      expectAccepted({ title: 'Case', baseUrl, steps });
    },
  );

  it('LinkedCaseAndCaseWithoutSteps_Linted_AreAccepted', () => {
    expectAccepted({
      title: 'Case',
      annotationId: '0198a000-0000-7000-8000-000000000003',
      baseUrl,
      steps: [],
    });
    expectAccepted({ title: 'Case', baseUrl, steps: [] });
  });

  it.each(hostile.map((text, index) => [index, text] as const))(
    'HostileTextNumber%i_InEveryTextPosition_IsAccepted',
    (_index, text) => {
      const named = text.length === 0 ? 'x' : text;
      const operations: Operation[] = [
        { op: 'click', target: { strategy: 'role', value: 'button', name: named } },
        { op: 'click', target: { strategy: 'label', value: named } },
        { op: 'click', target: { strategy: 'testid', value: named } },
        { op: 'click', target: { strategy: 'text', value: named } },
        { op: 'fill', target: { strategy: 'label', value: 'Name' }, value: text },
        { op: 'select', target: { strategy: 'label', value: 'Name' }, value: text },
        { op: 'expectValue', target: { strategy: 'label', value: 'Name' }, value: text },
      ];
      expectAccepted({
        title: text,
        annotationId: named,
        baseUrl,
        steps: [bound(1, operations, text)],
      });
    },
  );
});
