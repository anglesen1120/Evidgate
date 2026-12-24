// The wizard's sample run moves while the page is open, which no single corpus document can show.
// `?fixture.variant.listRuns=sample-run` opts in; a browser spec then drives the run through its
// states. Every body is a corpus document with the moving members replaced.

import type { HttpRequest } from '@angular/common/http';
import type { EvidenceRevision, RunPage, RunStateDto, RunSummary } from '@evidgate/sdk';

import { findFixtureEntry, type FixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';

export const SAMPLE_RUN_VARIANT = 'sample-run';
const RUN_ID = '018f0000-0000-7000-8000-000000000021';
const RERUN_ID = '018f0000-0000-7000-8000-000000000022';
const EVIDENCE_ID = '018f0000-0000-7000-8000-00000000f001';

export type SampleRunFixtureStage =
  'none' | 'created' | 'queued' | 'running' | 'collecting' | 'complete' | 'incomplete' | 'canceled';
export type SampleRunFixtureDecision = 'pending' | 'pass' | 'missing';

export interface SampleRunFixtureControl {
  set(stage: SampleRunFixtureStage, decision?: SampleRunFixtureDecision): void;
  /** The first run stays canceled and a newer one starts, at the running stage. */
  rerun(): void;
  /** Every later run read answers this status until `null`. */
  fail(status: 403 | 404 | 503 | null): void;
}

declare global {
  interface Window {
    evidgateSampleRunFixture?: SampleRunFixtureControl;
  }
}

const PATHS: Readonly<Record<SampleRunFixtureStage, readonly SampleRunFixtureStage[]>> = {
  none: [],
  created: ['created'],
  queued: ['created', 'queued'],
  running: ['created', 'queued', 'running'],
  collecting: ['created', 'queued', 'running', 'collecting'],
  complete: ['created', 'queued', 'running', 'collecting', 'complete'],
  incomplete: ['created', 'queued', 'running', 'collecting', 'incomplete'],
  canceled: ['created', 'queued', 'running', 'canceled'],
};

const DECISIONS: Readonly<Record<SampleRunFixtureDecision, string>> = {
  pending: 'ok',
  pass: 'evaluated-pass',
  missing: 'evaluated-fail-missing-shard',
};

const FAILURES = {
  403: ['getRun', 'detail-forbidden'],
  404: ['getRun', 'detail-not-found'],
  503: ['listRunAttempts', 'unavailable'],
} as const;

export class SampleRunFixtureScenario {
  private stage: SampleRunFixtureStage = 'none';
  private decision: SampleRunFixtureDecision = 'pending';
  private failure: 403 | 404 | 503 | null = null;
  private listed = false;
  private reran = false;
  private installed = false;

  entry(
    request: HttpRequest<unknown>,
    path: string,
    listVariant: string,
  ): FixtureEntry | undefined {
    if (listVariant !== SAMPLE_RUN_VARIANT || request.method !== 'GET') return undefined;
    this.install();
    if (/^\/projects\/[^/]+\/runs$/.test(path)) return this.list(request);
    const match = /^\/runs\/([^/]+)(\/attempts|\/decision|\/evidence-revisions)?$/.exec(path);
    const runId = match?.[1];
    if (match === null || (runId !== RUN_ID && runId !== RERUN_ID)) return undefined;
    if (match[2] === '/attempts') return findFixtureEntry('listRunAttempts', 'ok');
    if (match[2] === '/decision')
      return findFixtureEntry('getRunDecision', DECISIONS[this.decision]);
    if (match[2] === '/evidence-revisions') return this.revisions();
    return this.failed('getRun') ?? this.run(runId);
  }

  /** A finished run has one frozen revision; the number is the one its decision names. */
  private revisions(): FixtureEntry | undefined {
    const base = findFixtureEntry('listEvidenceRevisions', 'ok');
    if (!base) return undefined;
    const stage = this.stage;
    const items: EvidenceRevision[] =
      stage === 'complete' || stage === 'incomplete'
        ? [
            {
              revision_no: this.decision === 'missing' ? 2 : 1,
              created_at: '2026-10-20T08:04:00Z',
              completeness: stage,
              missing: stage === 'incomplete' ? ['missing_shard'] : [],
              evaluation_id: null,
            },
          ]
        : [];
    return withBody(base, { items, next_cursor: null });
  }

  /** Reads the opening state from the address, so a reload keeps it. */
  private install(): void {
    if (this.installed || typeof window === 'undefined') return;
    this.installed = true;
    const params = new URLSearchParams(window.location.search);
    const stage = params.get('fixture.sampleStage');
    if (stage !== null && stage in PATHS) this.stage = stage as SampleRunFixtureStage;
    const status = Number(params.get('fixture.sampleFailure'));
    if (status === 403 || status === 404 || status === 503) this.failure = status;
    window.evidgateSampleRunFixture = {
      set: (next, decision = 'pending') => {
        this.stage = next;
        this.decision = decision;
      },
      rerun: () => {
        this.reran = true;
        this.stage = 'running';
      },
      fail: (next) => {
        this.failure = next;
      },
    };
  }

  private list(request: HttpRequest<unknown>): FixtureEntry | undefined {
    // The wizard's own first read must succeed, or the step under review never opens.
    if (this.listed) {
      const failed = this.failed('listRuns');
      if (failed) return failed;
    }
    this.listed = true;
    const base = findFixtureEntry('listRuns', 'onboarding-run');
    if (!base) return undefined;
    const rows = (base.document.body as RunPage).items;
    const items =
      this.stage === 'none' || queryParameter(request.urlWithParams, 'cursor') !== null
        ? []
        : rows.flatMap((row) => this.listRows({ ...row, completeness: null, decision: null }));
    return withBody(base, { items, next_cursor: null });
  }

  private listRows(row: RunSummary): RunSummary[] {
    const stage = this.stage as RunSummary['state'];
    if (!this.reran) return [{ ...row, state: stage }];
    return [
      { ...row, state: 'canceled' },
      { ...row, run_id: RERUN_ID, created_at: '2027-01-01T00:00:00Z', state: stage },
    ];
  }

  private run(runId: string): FixtureEntry | undefined {
    const base = findFixtureEntry('getRun', 'onboarding-run-complete');
    if (!base) return undefined;
    const stage = this.reran && runId === RUN_ID ? 'canceled' : this.stage;
    const states = PATHS[stage];
    const finished = stage === 'complete' || stage === 'incomplete';
    return withBody(base, {
      ...(base.document.body as RunStateDto),
      run_id: runId,
      state: stage,
      current_evidence_revision_id: finished ? EVIDENCE_ID : null,
      version: states.length,
      state_history: states.map((state, index) => ({
        from_state: index === 0 ? null : states[index - 1],
        to_state: state,
        occurred_at: `2026-10-20T08:0${index}:00Z`,
      })),
    });
  }

  private failed(operation: 'getRun' | 'listRuns'): FixtureEntry | undefined {
    if (this.failure === null) return undefined;
    const [source, variant] = FAILURES[this.failure];
    const base = findFixtureEntry(source, variant);
    if (!base) return undefined;
    return { ...base, document: { ...base.document, operation_id: operation } };
  }
}

function withBody(base: FixtureEntry, body: unknown): FixtureEntry {
  return { ...base, document: { ...base.document, body } };
}
