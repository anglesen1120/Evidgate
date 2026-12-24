// Run factories of the manual-run fixture scenario: the open, closed, bound, large, markup and
// linked sample runs. Dev-only, like the rest of `core/dev-fixtures`.

import {
  MANUAL_ENV_REVISION,
  MANUAL_RELEASE_ACTIVE,
  MANUAL_RELEASE_DRAFT,
  MANUAL_RELEASE_UNREADABLE,
  MANUAL_RUN_PROJECT,
  RUN_BIG,
  RUN_BIG_CLOSED,
  RUN_BOUND,
  RUN_CLOSED,
  RUN_CLOSED_BOUND,
  RUN_DRAFT_BOUND,
  RUN_EMPLOYEE_ANY,
  RUN_LINKED,
  RUN_MARKUP,
  RUN_OPEN,
  SEED_EVIDENCE_REVISION,
  SEED_HASH,
  at,
  file,
  seedPoolCases,
  seedResultFor,
  stepsFor,
  type CaseSeed,
  type ResultSeed,
  type RunRecord,
} from './fixture-manual-run-seed';

function openRun(projectId: string): RunRecord {
  const seeds: CaseSeed[] = [
    {
      title: 'Sign in with the invited account',
      precondition: 'The invite mail was opened',
      steps: stepsFor(1),
      expected: 'The dashboard shows',
    },
    { title: 'Add a second address to the address book' },
    { title: 'Apply a fixed-value coupon at checkout' },
    { title: 'Refuse a coupon below the minimum' },
    { title: 'Keep the cart after a reload' },
    { title: 'Retry a declined card once' },
    { title: 'Show the estimated delivery window' },
    { title: 'Switch the interface language' },
    { title: 'Search an order by its code' },
    { title: 'Cancel an unpaid order' },
    { title: 'Upload a return photo' },
    { title: 'Print the order receipt' },
  ];
  const runId = RUN_OPEN;
  const cases = seedPoolCases(runId, seeds);
  seedResultFor(
    cases,
    new Map<number, ResultSeed[]>([
      [1, [{ status: 'passed', note: 'Signed in with the invited account.' }]],
      [2, [{ status: 'passed' }, { status: 'failed', note: 'Address stayed on the form.' }]],
      [3, [{ status: 'blocked', note: 'Coupon service was down.' }]],
      [4, [{ status: 'skipped' }]],
      [7, [{ status: 'passed', files: [file(11)] }]],
    ]),
    runId,
  );
  return {
    runId,
    projectId,
    name: 'Storefront regression, December build',
    buildLabel: 'storefront 2026.12.1-rc2',
    state: 'open',
    environmentRevisionId: MANUAL_ENV_REVISION,
    releaseId: null,
    createdAt: at(0),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  };
}

function closedRun(projectId: string): RunRecord {
  const runId = RUN_CLOSED;
  const cases = seedPoolCases(runId, [
    { title: 'Place an order as a guest' },
    { title: 'Place an order as a member' },
    { title: 'See the stock warning on the product page' },
    { title: 'Receive the order confirmation mail' },
    { title: 'Change the delivery address before dispatch' },
    { title: 'Track the parcel from the order page' },
  ]);
  seedResultFor(
    cases,
    new Map<number, ResultSeed[]>([
      [1, [{ status: 'passed', note: 'Guest checkout completed.' }]],
      [2, [{ status: 'failed', note: 'The member price was not applied.' }]],
      [3, [{ status: 'passed' }]],
      [4, [{ status: 'skipped', note: 'Mail server was not part of this build.' }]],
    ]),
    runId,
  );
  return {
    runId,
    projectId,
    name: 'Storefront release candidate 1',
    buildLabel: 'storefront 2026.11.9',
    state: 'closed',
    environmentRevisionId: MANUAL_ENV_REVISION,
    releaseId: null,
    createdAt: at(-600),
    closedAt: at(-120),
    evidenceRevisionId: SEED_EVIDENCE_REVISION,
    contentHash: SEED_HASH,
    cases,
  };
}

function closedBoundRun(projectId: string): RunRecord {
  const runId = RUN_CLOSED_BOUND;
  const cases = seedPoolCases(runId, [
    { title: 'Open the release dashboard' },
    { title: 'Compare two release versions' },
    { title: 'Close a run bound to an active release' },
  ]);
  seedResultFor(
    cases,
    new Map<number, ResultSeed[]>([
      [1, [{ status: 'passed', note: 'Dashboard opened.' }]],
      [2, [{ status: 'failed', note: 'Version labels overlapped.' }]],
    ]),
    runId,
  );
  return {
    runId,
    projectId,
    name: 'Storefront release candidate 2',
    buildLabel: 'storefront 2026.11.12',
    state: 'closed',
    environmentRevisionId: MANUAL_ENV_REVISION,
    releaseId: MANUAL_RELEASE_ACTIVE,
    createdAt: at(-500),
    closedAt: at(-90),
    evidenceRevisionId: SEED_EVIDENCE_REVISION,
    contentHash: SEED_HASH,
    cases,
  };
}

function boundRun(projectId: string): RunRecord {
  const runId = RUN_BOUND;
  const cases = seedPoolCases(runId, [
    { title: 'Open the release dashboard' },
    { title: 'Compare two release versions' },
    { title: 'Export the release evidence' },
    { title: 'Bind a run to a release' },
    { title: 'Close a run with no result' },
  ]);
  return {
    runId,
    projectId,
    name: 'Storefront 2026.12 release check',
    buildLabel: 'storefront 2026.12.0',
    state: 'open',
    environmentRevisionId: MANUAL_ENV_REVISION,
    releaseId: MANUAL_RELEASE_ACTIVE,
    createdAt: at(-200),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  };
}

function draftBoundRun(projectId: string): RunRecord {
  const runId = RUN_DRAFT_BOUND;
  const cases = seedPoolCases(runId, [{ title: 'Check a run bound to a draft release' }]);
  return {
    runId,
    projectId,
    name: 'Release candidate draft check',
    buildLabel: 'storefront 2026.12.0-rc0',
    state: 'open',
    environmentRevisionId: null,
    releaseId: MANUAL_RELEASE_DRAFT,
    createdAt: at(-180),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  };
}

function bigRun(projectId: string, closed: boolean): RunRecord {
  const runId = closed ? RUN_BIG_CLOSED : RUN_BIG;
  const cases = seedPoolCases(
    runId,
    Array.from({ length: 500 }, (_, index) => ({
      title: `Case number ${index + 1} of the large regression`,
      steps: [{ action: `Step one of case ${index + 1}`, expected: `Case ${index + 1} passes` }],
    })),
  );
  if (closed) {
    seedResultFor(
      cases,
      new Map(
        cases
          .filter((row) => row.position % 5 === 0)
          .map((row) => [row.position, [{ status: 'passed' as const }]]),
      ),
      runId,
    );
  }
  return {
    runId,
    projectId,
    name: closed ? 'Large regression, closed' : 'Large regression, 500 cases',
    buildLabel: 'storefront 2026.12.2',
    state: closed ? 'closed' : 'open',
    environmentRevisionId: null,
    releaseId: null,
    createdAt: at(closed ? -400 : -30),
    closedAt: closed ? at(-20) : null,
    evidenceRevisionId: closed ? SEED_EVIDENCE_REVISION : null,
    contentHash: closed ? SEED_HASH : null,
    cases,
  };
}

const RLM = '\u200f';
const LRM = '\u200e';
const ZWNJ = '\u200c';

function markupRun(projectId: string): RunRecord {
  const runId = RUN_MARKUP;
  const cases = seedPoolCases(runId, [
    {
      title: `<img src=x onerror="alert('x')"> script check ${RLM}reverse`,
      precondition: `<b>not bold</b> ${LRM}`,
      steps: [
        { action: `<script>alert(1)</script> type ${ZWNJ}here`, expected: `<i>seen as text</i>` },
      ],
    },
    {
      title: `Tiếng Việt ${ZWNJ}có dấu: kiểm tra địa chỉ giao hàng ${LRM}`,
      precondition: 'Điều kiện: tài khoản đã xác minh',
      steps: [{ action: 'Mở trang thanh toán', expected: 'Trang hiển thị đúng' }],
    },
  ]);
  seedResultFor(
    cases,
    new Map<number, ResultSeed[]>([
      [
        1,
        [
          {
            status: 'failed',
            note: `<b>note</b> <script>alert(2)</script> ${RLM}${LRM} and ${ZWNJ}a`,
            files: [
              file(31, {
                fileName: `<img src=y onerror=alert(3)>.png`,
                state: 'ready',
                scanState: 'clean',
              }),
            ],
          },
        ],
      ],
    ]),
    runId,
  );
  return {
    runId,
    projectId,
    name: `<b>Release</b> ${RLM}${LRM}storefront ${ZWNJ}12`,
    buildLabel: `<svg onload=alert(4)> ${RLM}build-12`,
    state: 'open',
    environmentRevisionId: null,
    releaseId: null,
    createdAt: at(-40),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  };
}

function linkedRun(projectId: string): RunRecord {
  const runId = RUN_LINKED;
  const cases = seedPoolCases(runId, [
    { title: 'Linked files: clean, pending and flagged' },
    { title: 'Linked files: refused, expired and pending upload' },
  ]);
  seedResultFor(
    cases,
    new Map<number, ResultSeed[]>([
      [
        1,
        [
          {
            status: 'passed',
            note: 'Three files need review.',
            files: [file(1), file(2, { scanState: 'pending' }), file(3, { scanState: 'flagged' })],
          },
        ],
      ],
      [
        2,
        [
          {
            status: 'failed',
            files: [
              file(4, { state: 'rejected', scanState: null }),
              file(5, { state: 'deleted', scanState: null }),
              file(6, { state: 'uploaded', scanState: null }),
            ],
          },
        ],
      ],
    ]),
    runId,
  );
  return {
    runId,
    projectId,
    name: 'Storefront evidence samples',
    buildLabel: 'storefront 2026.12.3',
    state: 'open',
    environmentRevisionId: null,
    releaseId: null,
    createdAt: at(-20),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  };
}

function employeeRun(projectId: string): RunRecord {
  const runId = RUN_EMPLOYEE_ANY;
  const cases = seedPoolCases(runId, [{ title: 'Smoke check after a deploy' }]);
  return {
    runId,
    projectId,
    name: 'Post-deploy smoke check',
    buildLabel: 'storefront 2026.12.0-hotfix',
    state: 'open',
    environmentRevisionId: MANUAL_ENV_REVISION,
    releaseId: MANUAL_RELEASE_UNREADABLE,
    createdAt: at(-10),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  };
}

/** The runs a fresh scenario holds, in list order (newest first is applied by the reader). */
export function seedRuns(projectId: string = MANUAL_RUN_PROJECT): RunRecord[] {
  return [
    openRun(projectId),
    closedRun(projectId),
    closedBoundRun(projectId),
    boundRun(projectId),
    draftBoundRun(projectId),
    bigRun(projectId, false),
    bigRun(projectId, true),
    markupRun(projectId),
    linkedRun(projectId),
    employeeRun(projectId),
  ];
}

/** Pinned case content for a case the create action took from the approved pool. */
export function poolCaseContent(caseId: string, position: number): Record<string, unknown> {
  return {
    code: `MR-${String(position).padStart(3, '0')}`,
    title: `Approved case ${position} for selection ${caseId.slice(-4)}`,
    precondition: 'The project is open',
    steps: stepsFor(position),
    expected: 'The result matches the expectation',
  };
}
