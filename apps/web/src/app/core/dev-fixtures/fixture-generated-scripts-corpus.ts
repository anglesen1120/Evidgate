// The generated scripts the fixture scenario serves: every screen state has its own named script
// id, and list rows, step bindings, run evidence, source text and hashes are derived from these
// definitions, so one edit to a definition is the single source of that script's state.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type {
  GeneratedScriptDetailDto,
  ProjectTestabilityDto,
  ScriptRetireReason,
  ScriptRunEvidenceDto,
  ScriptStepBindingDto,
} from '@evidgate/sdk';

export type ScriptState = GeneratedScriptDetailDto['state'];
type ScriptLintState = GeneratedScriptDetailDto['lint_state'];
type RunOutcome = ScriptRunEvidenceDto['outcome'];
type RunReason = NonNullable<ScriptRunEvidenceDto['reason']>;
type RunOrigin = ScriptRunEvidenceDto['run_origin'];

export const SCRIPT_PROJECT = '018f0000-0000-7000-8000-00000000a810';
export const SCRIPT_ACTOR = 'user:018f0000-0000-7000-8000-000000000001';
export const SCRIPT_ENVIRONMENT = 'web-chromium';
export const SCRIPT_ENVIRONMENT_REVISION = '018f0000-0000-7000-8000-00000000e810';

/** The build commits the run evidence names: one main build, two others for mixed-build evidence. */
export const COMMIT_MAIN = 'a1b2c3d4e5f60718293a4b5c6d7e8f9012345678';
export const COMMIT_OTHER = 'b2c3d4e5f60718293a4b5c6d7e8f9012345678901';
export const COMMIT_THIRD = 'c3d4e5f60718293a4b5c6d7e8f90123456789012';

/** The named script ids: one per reachable screen state. */
export const SCRIPT_IDS = {
  unbound: '018f0000-0000-7000-8000-00000000a001',
  ready: '018f0000-0000-7000-8000-00000000a002',
  approved: '018f0000-0000-7000-8000-00000000a003',
  active: '018f0000-0000-7000-8000-00000000a004',
  flaky: '018f0000-0000-7000-8000-00000000a005',
  mixed: '018f0000-0000-7000-8000-00000000a006',
  retired: '018f0000-0000-7000-8000-00000000a007',
  lintFailed: '018f0000-0000-7000-8000-00000000a008',
  lintUnavailable: '018f0000-0000-7000-8000-00000000a009',
  caseNotApproved: '018f0000-0000-7000-8000-00000000a00a',
  long: '018f0000-0000-7000-8000-00000000a00b',
  hostile: '018f0000-0000-7000-8000-00000000a00c',
  oneGreen: '018f0000-0000-7000-8000-00000000a00d',
  approvedUnbound: '018f0000-0000-7000-8000-00000000a00e',
  activatable: '018f0000-0000-7000-8000-00000000a00f',
} as const;

/** How many computed filler rows the 100-row list variant holds. */
export const FILLER_ROW_COUNT = 100;

/** The script revision hash every counted run claims; the UI never compares it. */
const REVISION_HASH = 'sha256:' + '7d'.repeat(32);

/** Deterministic 64-hex content address for a text, so a stored hash never drifts from its text. */
export function digestOf(text: string): string {
  const seeds = [0x811c9dc5, 0x01000193, 0x9e3779b9, 0x85ebca6b];
  const parts = seeds.map((seed) => {
    let h = seed >>> 0;
    for (let i = 0; i < text.length; i++) {
      h = Math.imul(h ^ text.charCodeAt(i), 0x01000193) >>> 0;
    }
    return h.toString(16).padStart(8, '0');
  });
  return 'sha256:' + parts.join('') + [...parts].reverse().join('');
}

const CREATED_BASE = Date.UTC(2026, 11, 14, 9, 0, 0);
const RUN_BASE = Date.UTC(2026, 11, 16, 10, 0, 0);
const HOUR = 3_600_000;

export function createdAgo(index: number): string {
  return new Date(CREATED_BASE - index * HOUR).toISOString();
}

export function runFinished(step: number): string {
  return new Date(RUN_BASE + step * HOUR).toISOString();
}

export function runEvidence(
  id: number,
  outcome: RunOutcome,
  finishedAt: string,
  build: { readonly commit?: string; readonly envRev?: string; readonly origin?: RunOrigin } = {},
  extra: {
    readonly reason?: RunReason;
    readonly attemptNo?: number;
  } = {},
): ScriptRunEvidenceDto {
  return {
    run_id: `018f0000-0000-7000-8000-00000000e${id.toString(16).padStart(3, '0')}`,
    outcome,
    ...(extra.reason === undefined ? {} : { reason: extra.reason }),
    run_origin: build.origin ?? 'ci',
    script_revision_hash: REVISION_HASH,
    ...(build.commit === undefined ? {} : { test_commit: build.commit }),
    ...(build.envRev === undefined ? {} : { environment_revision_id: build.envRev }),
    ...(extra.attemptNo === undefined ? {} : { attempt_no: extra.attemptNo }),
    finished_at: finishedAt,
  };
}

const ACTIONS: readonly ((n: number) => string)[] = [
  (n) => `  await page.getByTestId('control-${n}').click();`,
  (n) => `  await page.getByLabel('Field ${n}').fill('value ${n}');`,
  (n) => `  await expect(page.getByTestId('result-${n}')).toBeVisible();`,
  (n) => `  await page.getByTestId('choice-${n}').selectOption('open');`,
  (n) => `  await page.getByRole('button', { name: 'Continue ${n}' }).click();`,
];

function bodyOf(code: string, steps: number): string {
  const lines = [
    "import { test, expect } from '@playwright/test';",
    '',
    `test(${JSON.stringify(code)}, async ({ page }) => {`,
    "  await page.goto('/projects');",
  ];
  for (let n = 1; n <= steps; n++) {
    const action = ACTIONS[(n - 1) % ACTIONS.length];
    if (action !== undefined) lines.push(action(n));
  }
  lines.push('});', '');
  return lines.join('\n');
}

const ZERO_WIDTH_SPACE = '\u200B';
const RTL_OVERRIDE = '\u202E';
const LONG_LINE = `const payload = '${'#'.repeat(5200)}';`;

/** Source text that reads as hostile if rendered as markup, wrapped badly or shown unescaped. */
export const HOSTILE_CONTENT = [
  '// <b>markup</b> and <img src=x onerror=alert(1)> must render as text.',
  'const banner = \'<script>alert("xss")</script>\';',
  `const note = 'reversed ${RTL_OVERRIDE}text with hidden${ZERO_WIDTH_SPACE}joiner and bidi$_marker';`,
  LONG_LINE,
  "await page.getByTestId('submit').click();",
  '',
].join('\n');

export interface ScriptDefinition {
  readonly id: string;
  readonly caseId: string;
  readonly caseCode: string;
  readonly caseVersionNo: number;
  readonly caseNotApproved?: boolean;
  readonly state: ScriptState;
  readonly lintState: ScriptLintState;
  readonly steps: number;
  readonly unbound?: readonly number[];
  readonly notApplicable?: readonly number[];
  readonly runs: readonly ScriptRunEvidenceDto[];
  readonly approvedAt?: string;
  readonly activatedAt?: string;
  readonly retiredAt?: string;
  readonly retireReason?: ScriptRetireReason;
  readonly content?: string;
}

export interface ScriptSpec {
  readonly id: string;
  readonly caseId: string;
  readonly caseCode: string;
  readonly caseVersionNo: number;
  readonly caseNotApproved: boolean;
  readonly state: ScriptState;
  readonly lintState: ScriptLintState;
  readonly createdAt: string;
  readonly content: string;
  readonly contentHash: string;
  readonly steps: readonly ScriptStepBindingDto[];
  readonly runs: readonly ScriptRunEvidenceDto[];
  readonly approvedAt?: string;
  readonly activatedAt?: string;
  readonly retiredAt?: string;
  readonly retireReason?: ScriptRetireReason;
}

const LOCATOR_STRATEGIES = ['role', 'label', 'testid', 'text', 'css'] as const;

function stepBinding(no: number, def: ScriptDefinition): ScriptStepBindingDto {
  if (def.notApplicable?.includes(no) === true) {
    return { no, binding_state: 'not_applicable', reason: 'navigation_only', source: 'rules' };
  }
  if (def.unbound?.includes(no) === true) {
    return { no, binding_state: 'unbound', reason: 'no_candidate', source: 'none' };
  }
  const strategy = LOCATOR_STRATEGIES[(no - 1) % LOCATOR_STRATEGIES.length] ?? 'role';
  return {
    no,
    binding_state: 'bound',
    source: 'rules',
    locator: {
      strategy,
      value: strategy === 'text' ? `Continue ${no}` : `control-${no}`,
      ...(strategy === 'role' ? { name: 'button' } : {}),
    },
    pre_action_check: { exists: true, unique: true, visible: true, enabled: true },
  };
}

export function specOf(def: ScriptDefinition, createdAt: string): ScriptSpec {
  const content = def.content ?? bodyOf(`${def.caseCode}-${def.id.slice(-4)}`, def.steps);
  const steps: ScriptStepBindingDto[] = [];
  for (let no = 1; no <= def.steps; no++) {
    steps.push(stepBinding(no, def));
  }
  return {
    id: def.id,
    caseId: def.caseId,
    caseCode: def.caseCode,
    caseVersionNo: def.caseVersionNo,
    caseNotApproved: def.caseNotApproved === true,
    state: def.state,
    lintState: def.lintState,
    createdAt,
    content,
    contentHash: digestOf(content),
    steps,
    runs: def.runs,
    ...(def.approvedAt === undefined ? {} : { approvedAt: def.approvedAt }),
    ...(def.activatedAt === undefined ? {} : { activatedAt: def.activatedAt }),
    ...(def.retiredAt === undefined ? {} : { retiredAt: def.retiredAt }),
    ...(def.retireReason === undefined ? {} : { retireReason: def.retireReason }),
  };
}

export function caseIdOf(index: number): string {
  return `018f0000-0000-7000-8000-00000000d${(index + 1).toString(16).padStart(3, '0')}`;
}

export function nameOf(index: number): string {
  return `S810C-${(index + 1).toString().padStart(3, '0')}`;
}

export const mainBuild = { commit: COMMIT_MAIN, envRev: SCRIPT_ENVIRONMENT_REVISION } as const;

const DEFINITIONS: readonly ScriptDefinition[] = [
  {
    id: SCRIPT_IDS.unbound,
    caseId: caseIdOf(0),
    caseCode: nameOf(0),
    caseVersionNo: 2,
    state: 'draft',
    lintState: 'passed',
    steps: 6,
    unbound: [3, 5],
    runs: [],
  },
  {
    id: SCRIPT_IDS.ready,
    caseId: caseIdOf(1),
    caseCode: nameOf(1),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 5,
    runs: [],
  },
  {
    id: SCRIPT_IDS.approved,
    caseId: caseIdOf(2),
    caseCode: nameOf(2),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 4,
    runs: [],
    approvedAt: createdAgo(2),
  },
  {
    id: SCRIPT_IDS.active,
    caseId: caseIdOf(3),
    caseCode: nameOf(3),
    caseVersionNo: 1,
    state: 'active',
    lintState: 'passed',
    steps: 5,
    runs: [
      runEvidence(1, 'green', runFinished(1), mainBuild),
      runEvidence(2, 'green', runFinished(2), mainBuild),
      runEvidence(3, 'green', runFinished(3), mainBuild),
    ],
    approvedAt: createdAgo(3),
    activatedAt: createdAgo(3),
  },
  {
    id: SCRIPT_IDS.flaky,
    caseId: caseIdOf(4),
    caseCode: nameOf(4),
    caseVersionNo: 2,
    state: 'flaky',
    lintState: 'passed',
    steps: 4,
    runs: [
      runEvidence(
        4,
        'excluded',
        runFinished(0),
        { ...mainBuild, origin: 'local' },
        {
          reason: 'origin_not_ci',
        },
      ),
      runEvidence(5, 'red', runFinished(1), mainBuild, { attemptNo: 1 }),
      runEvidence(6, 'green', runFinished(2), mainBuild, { attemptNo: 1 }),
      runEvidence(7, 'green', runFinished(3), mainBuild, { attemptNo: 1 }),
    ],
    approvedAt: createdAgo(4),
  },
  {
    id: SCRIPT_IDS.mixed,
    caseId: caseIdOf(5),
    caseCode: nameOf(5),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 4,
    runs: [
      runEvidence(8, 'green', runFinished(1), {
        commit: COMMIT_OTHER,
        envRev: '018f0000-0000-7000-8000-00000000e811',
      }),
      runEvidence(9, 'green', runFinished(2), {
        commit: COMMIT_THIRD,
        envRev: '018f0000-0000-7000-8000-00000000e812',
      }),
      runEvidence(10, 'green', runFinished(3), mainBuild),
    ],
    approvedAt: createdAgo(5),
  },
  {
    id: SCRIPT_IDS.retired,
    caseId: caseIdOf(6),
    caseCode: nameOf(6),
    caseVersionNo: 1,
    state: 'retired',
    lintState: 'passed',
    steps: 3,
    runs: [runEvidence(11, 'excluded', runFinished(2), mainBuild, { reason: 'script_retired' })],
    retiredAt: createdAgo(6),
    retireReason: 'superseded',
  },
  {
    id: SCRIPT_IDS.lintFailed,
    caseId: caseIdOf(7),
    caseCode: nameOf(7),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'failed',
    steps: 4,
    runs: [],
  },
  {
    id: SCRIPT_IDS.lintUnavailable,
    caseId: caseIdOf(8),
    caseCode: nameOf(8),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'unavailable',
    steps: 4,
    runs: [],
  },
  {
    id: SCRIPT_IDS.caseNotApproved,
    caseId: caseIdOf(9),
    caseCode: nameOf(9),
    caseVersionNo: 1,
    caseNotApproved: true,
    state: 'draft',
    lintState: 'passed',
    steps: 4,
    runs: [],
  },
  {
    id: SCRIPT_IDS.long,
    caseId: caseIdOf(10),
    caseCode: nameOf(10),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 200,
    notApplicable: [50, 100],
    runs: [],
  },
  {
    id: SCRIPT_IDS.hostile,
    caseId: caseIdOf(11),
    caseCode: nameOf(11),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'unavailable',
    steps: 3,
    runs: [],
    content: HOSTILE_CONTENT,
  },
  {
    id: SCRIPT_IDS.oneGreen,
    caseId: caseIdOf(12),
    caseCode: nameOf(12),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 3,
    runs: [runEvidence(12, 'green', runFinished(3), mainBuild)],
    approvedAt: createdAgo(12),
  },
  {
    id: SCRIPT_IDS.approvedUnbound,
    caseId: caseIdOf(13),
    caseCode: nameOf(13),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 4,
    unbound: [2, 4],
    runs: [],
    approvedAt: createdAgo(13),
  },
  {
    id: SCRIPT_IDS.activatable,
    caseId: caseIdOf(14),
    caseCode: nameOf(14),
    caseVersionNo: 1,
    state: 'draft',
    lintState: 'passed',
    steps: 4,
    runs: [
      runEvidence(13, 'green', runFinished(1), mainBuild),
      runEvidence(14, 'green', runFinished(2), mainBuild),
      runEvidence(15, 'green', runFinished(3), mainBuild),
    ],
    approvedAt: createdAgo(14),
  },
];

/** The newest-first default list order: the named scripts only. */
export const NAMED_SPECS: readonly ScriptSpec[] = DEFINITIONS.map((def, index) =>
  specOf(def, createdAgo(index)),
);

/** The project's testability variants: the measured score, no evidence yet, and never measured. */
export const TESTABILITY_VARIANTS: Readonly<Record<string, ProjectTestabilityDto>> = {
  ok: {
    score: 72,
    measured_at: '2026-12-16T08:30:00.000Z',
    formula_version: 1,
    evidence_counts: {
      bound: 286,
      not_applicable: 18,
      unbound: 41,
      cases: 32,
      cases_without_element_steps: 3,
    },
  },
  'no-evidence': {
    score: null,
    measured_at: '2026-12-16T08:30:00.000Z',
    formula_version: 1,
    evidence_counts: {
      bound: 0,
      not_applicable: 0,
      unbound: 0,
      cases: 0,
      cases_without_element_steps: 0,
    },
    unavailable_reason: 'no_evidence',
  },
  'never-measured': {
    score: null,
    formula_version: 1,
    evidence_counts: {
      bound: 0,
      not_applicable: 0,
      unbound: 0,
      cases: 0,
      cases_without_element_steps: 0,
    },
    unavailable_reason: 'no_evidence',
  },
};
