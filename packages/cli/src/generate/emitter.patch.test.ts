// The patch verdict over scripts the real emitter prints: a one-step locator repair is accepted,
// and whatever is accepted is the baseline again once the old locator call is put back.
import { lintScript, validatePatch } from '@evidgate/healing-validator';
import { contentHashOf, locatorExpression } from '@evidgate/healing-validator/script-text';
import { describe, expect, it } from 'vitest';

import { emitScriptBody, type EmitInput } from './emitter.js';
import { deriveScriptIdentity } from './scriptId.js';
import type { BoundStep, Locator, Operation } from './types.js';

const baseUrl = 'https://staging.example.test/app/';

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

/** The repaired text keeps the baseline's header line: a repair is not a new generation. */
function repairedFor(baseline: string, input: EmitInput): string {
  return `${baseline.slice(0, baseline.indexOf('\n'))}\n${emitScriptBody(input)}`;
}

function bound(no: number, operations: readonly Operation[]): BoundStep {
  return { no, title: `Step ${no}`, state: 'bound', operations };
}

/** Each locator with a repair the name rule allows. */
const repairs: readonly (readonly [Locator, Locator])[] = [
  [
    { strategy: 'role', value: 'button', name: 'Save order' },
    { strategy: 'role', value: 'link', name: 'Save the order' },
  ],
  [
    { strategy: 'label', value: 'Display name' },
    { strategy: 'label', value: 'Display names' },
  ],
  [
    { strategy: 'testid', value: 'save-button' },
    { strategy: 'testid', value: 'save-btn' },
  ],
  [
    { strategy: 'text', value: 'Welcome back' },
    { strategy: 'text', value: 'Welcome back!' },
  ],
  [
    { strategy: 'css', value: '#save' },
    { strategy: 'css', value: 'form.profile input[name="nickname"]' },
  ],
];
const knownTestIds = ['save-btn'];

const operations: Readonly<Record<string, (target: Locator) => Operation>> = {
  click: (target) => ({ op: 'click', target }),
  fill: (target) => ({ op: 'fill', target, value: 'Ada "Lovelace"' }),
  select: (target) => ({ op: 'select', target, value: 'vi' }),
  check: (target) => ({ op: 'check', target }),
  expectVisible: (target) => ({ op: 'expectVisible', target }),
  expectValue: (target) => ({ op: 'expectValue', target, value: 'Ada' }),
};

const corpus = repairs.flatMap(([from, to]) =>
  Object.entries(operations).map(([name, make]) => [from.strategy, name, from, to, make] as const),
);

describe('verdict over emitted scripts', () => {
  it.each(corpus)('%s_%s_RepairedInOneStep_IsAccepted', (_strategy, _name, from, to, make) => {
    const input = (target: Locator): EmitInput => ({
      title: 'Case',
      annotationId: 'case-1',
      baseUrl,
      steps: [
        bound(1, [{ op: 'goto', path: '/cart' }, make(target)]),
        bound(2, [make(from), { op: 'expectUrl', path: '/done' }]),
      ],
    });
    const baseline = scriptFor(input(from));
    const step = input(to).steps[0];
    const patched = repairedFor(baseline, {
      ...input(from),
      steps: [step ?? bound(1, []), ...input(from).steps.slice(1)],
    });

    expect(lintScript(baseline).findings).toEqual([]);
    expect(lintScript(patched).findings).toEqual([]);
    const verdict = validatePatch(baseline, patched, { knownTestIds });
    expect(verdict.reason_code).toBeUndefined();
    expect(verdict.patched_content_hash).toBe(contentHashOf(patched));
    // Only the first call differs: every byte before and after it is the baseline's.
    expect(patched).toBe(baseline.replace(locatorExpression(from), locatorExpression(to)));
  });

  it('HiddenAssertionSubject_Repaired_IsRefusedAsWeakened', () => {
    const input = (value: string): EmitInput => ({
      title: 'Case',
      baseUrl,
      steps: [bound(1, [{ op: 'expectHidden', target: { strategy: 'css', value } }])],
    });
    const baseline = scriptFor(input('#spinner'));
    const verdict = validatePatch(baseline, repairedFor(baseline, input('#busy')));
    expect(verdict.reason_code).toBe('assertion_weakened');
  });

  const idle: readonly (readonly [string, readonly BoundStep[]])[] = [
    ['NoSteps', []],
    ['EmptyNotApplicableStep', [notApplicable(1, [])]],
    ['OnlyTheOpeningAsAStep', [bound(1, [{ op: 'goto', path: '' }])]],
    [
      'UnboundStep',
      [{ no: 1, title: 'S', state: 'unbound', reason: 'no_candidate', operations: [] }],
    ],
  ];

  it.each(idle)('%s_Emitted_IsStillAcceptedByTheLint', (_, steps) => {
    expect(lintScript(scriptFor({ title: 'Case', baseUrl, steps })).findings).toEqual([]);
  });
});

function notApplicable(no: number, ops: readonly Operation[]): BoundStep {
  return { no, title: 'S', state: 'not_applicable', reason: 'data_setup', operations: ops };
}

/** mulberry32: the same seed gives the same scripts and edits on every machine. */
function random(seed: number): (limit: number) => number {
  let state = seed;
  return (limit) => {
    state = (state + 0x6d2b79f5) | 0;
    let mixed = Math.imul(state ^ (state >>> 15), 1 | state);
    mixed ^= mixed + Math.imul(mixed ^ (mixed >>> 7), 61 | mixed);
    return ((mixed ^ (mixed >>> 14)) >>> 0) % limit;
  };
}

function pick<T>(next: (limit: number) => number, from: readonly T[]): T {
  const item = from[next(from.length)];
  if (item === undefined) throw new Error('nothing to pick');
  return item;
}

const targets = repairs.flat();
const makers = [
  ...Object.values(operations),
  (target: Locator): Operation => ({ op: 'expectHidden', target }),
];
/** A printed locator call: its strings may hold any character, the parentheses outside them none. */
const locatorCall =
  /page\.(?:getByRole|getByLabel|getByTestId|getByText|locator)\((?:"(?:[^"\\]|\\.)*"|[^)"])*\)/g;

type Edit = (text: string, next: (limit: number) => number) => string;

function onLines(text: string, change: (lines: string[], at: number) => void, at: number): string {
  const lines = text.split('\n');
  change(lines, at % lines.length);
  return lines.join('\n');
}

function replaceNth(text: string, pattern: RegExp, nth: number, by: (found: string) => string) {
  const total = text.match(pattern)?.length ?? 0;
  let seen = 0;
  return total === 0
    ? text
    : text.replace(pattern, (found) => (seen++ === nth % total ? by(found) : found));
}

const locatorEdit: Edit = (text, next) =>
  replaceNth(text, locatorCall, next(100), () => locatorExpression(pick(next, targets)));

const edits: readonly Edit[] = [
  locatorEdit,
  locatorEdit,
  locatorEdit,
  (text, next) => {
    const at = next(text.length);
    return text.slice(0, at) + text.slice(at + 1);
  },
  (text, next) => {
    const at = next(text.length);
    return text.slice(0, at) + pick(next, [' ', '\n', 's', '!', '"', ';']) + text.slice(at);
  },
  (text, next) => onLines(text, (lines, at) => lines.splice(at, 1), next(1000)),
  (text, next) => onLines(text, (lines, at) => lines.splice(at, 0, lines[at] ?? ''), next(1000)),
  (text, next) => replaceNth(text, /"(?:[^"\\]|\\.)*"/g, next(100), () => '"changed"'),
  (text, next) =>
    replaceNth(text, /\.(?:click|check|toBeVisible)\(\)/g, next(100), () => '.hover()'),
];

function randomScript(next: (limit: number) => number): string {
  const steps = Array.from({ length: 1 + next(3) }, (_, index) =>
    bound(
      index + 1,
      Array.from({ length: 1 + next(3) }, () => pick(next, makers)(pick(next, targets))),
    ),
  );
  return scriptFor({ title: 'Case', baseUrl, steps });
}

describe('verdict over random single edits', () => {
  it('AcceptedEdit_WithTheOldCallPutBack_IsTheBaselineByteForByte', () => {
    const next = random(824);
    let accepted = 0;
    let refused = 0;
    for (let round = 0; round < 400; round += 1) {
      const baseline = randomScript(next);
      const patched = pick(next, edits)(baseline, next);
      const verdict = validatePatch(baseline, patched, { knownTestIds });
      if (verdict.verdict === 'reject') {
        refused += 1;
        continue;
      }
      accepted += 1;
      const old = baseline.match(locatorCall) ?? [];
      let at = 0;
      expect(patched.replace(locatorCall, () => old[at++] ?? '')).toBe(baseline);
      expect(patched).not.toBe(baseline);
    }
    // Both answers must occur, or the property above is checked on nothing.
    expect(accepted).toBeGreaterThan(20);
    expect(refused).toBeGreaterThan(100);
  }, 60_000);
});
