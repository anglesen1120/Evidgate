import type {
  GeneratedScriptContentDto,
  GeneratedScriptDetailDto,
  ProjectTestabilityDto,
} from '@evidgate/sdk';
import {
  COMMIT_MAIN,
  HOSTILE_CONTENT,
  NAMED_SPECS,
  SCRIPT_IDS,
} from './fixture-generated-scripts-corpus';
import { FILLER_SPECS, scriptSpecOf } from './fixture-generated-scripts-filler';
import { GeneratedScriptsFixtureScenario } from './fixture-generated-scripts';
import {
  PROJECT,
  REQUEST_ID,
  SCRIPTS,
  bodyOf,
  call,
  detailResponse,
  entryOf,
  errorOf,
  listResponse,
  resetWriteKeys,
  statusOf,
} from './fixture-generated-scripts.test-support';

describe('Generated-scripts fixture scenario', () => {
  let scenario: GeneratedScriptsFixtureScenario;

  beforeEach(() => {
    scenario = new GeneratedScriptsFixtureScenario();
    resetWriteKeys();
  });

  describe('listGeneratedScripts', () => {
    it('answers the default page newest first with the served state, counts and signal', () => {
      const page = listResponse(scenario);
      expect(page.items.map((row) => row.script_id)).toEqual(NAMED_SPECS.map((spec) => spec.id));
      expect(page.next_cursor).toBeNull();
      const active = page.items.find((row) => row.script_id === SCRIPT_IDS.active);
      expect(active).toMatchObject({
        state: 'active',
        environment_key: 'web-chromium',
        bound_count: 5,
        unbound_count: 0,
        not_applicable_count: 0,
        lint_state: 'passed',
        revision_state: 'approved',
        stability: { signal: 'stable', build: { test_commit: COMMIT_MAIN } },
      });
      const activeSpec = scriptSpecOf(SCRIPT_IDS.active);
      expect(active?.manual_case).toEqual({
        id: activeSpec?.caseId,
        code: activeSpec?.caseCode,
        version_no: activeSpec?.caseVersionNo,
      });
      const unbound = page.items.find((row) => row.script_id === SCRIPT_IDS.unbound);
      expect(unbound).toMatchObject({ bound_count: 4, unbound_count: 2, revision_state: 'none' });
      expect(page.items.find((row) => row.script_id === SCRIPT_IDS.flaky)?.stability.signal).toBe(
        'unstable',
      );
      const mixed = page.items.find((row) => row.script_id === SCRIPT_IDS.mixed);
      expect(mixed?.stability.signal).toBe('insufficient');
      expect(mixed?.stability.build?.test_commit).toBe(COMMIT_MAIN);
      expect(mixed?.revision_state).toBe('approved');
      expect(
        page.items.find((row) => row.script_id === SCRIPT_IDS.lintUnavailable)?.lint_state,
      ).toBe('unavailable');
      expect(page.items.find((row) => row.script_id === SCRIPT_IDS.retired)?.state).toBe('retired');
    });

    it('honours state, case and revision_state filters and answers an unmatched filter empty', () => {
      expect(listResponse(scenario, '?state=flaky').items.map((row) => row.script_id)).toEqual([
        SCRIPT_IDS.flaky,
      ]);
      const unboundSpec = scriptSpecOf(SCRIPT_IDS.unbound);
      if (unboundSpec === undefined) throw new Error('no unbound spec');
      expect(
        listResponse(scenario, `?case=${unboundSpec.caseId}`).items.map((row) => row.script_id),
      ).toEqual([SCRIPT_IDS.unbound]);
      expect(listResponse(scenario, `?case=${unboundSpec.caseId}&state=active`).items).toEqual([]);
      const noRevision = listResponse(scenario, '?revision_state=none').items.map(
        (row) => row.script_id,
      );
      expect(noRevision).toContain(SCRIPT_IDS.ready);
      expect(noRevision).not.toContain(SCRIPT_IDS.active);
      const approved = listResponse(scenario, '?revision_state=approved').items.map(
        (row) => row.script_id,
      );
      expect(approved).toContain(SCRIPT_IDS.active);
      expect(approved).not.toContain(SCRIPT_IDS.ready);
    });

    it('refuses invalid filter, limit and cursor values with 422 request_invalid', () => {
      for (const query of [
        '?state=bogus',
        '?case=not-a-uuid',
        '?revision_state=pending',
        '?limit=0',
        '?limit=101',
        '?limit=abc',
        '?cursor=bogus',
      ]) {
        const entry = call(scenario, 'GET', SCRIPTS + query);
        expect(statusOf(entry)).toBe(422);
        expect(errorOf(entry).code).toBe('request_invalid');
      }
    });

    it('pages by limit and cursor to the last row and back', () => {
      const first = listResponse(scenario, '?limit=6');
      expect(first.items).toHaveLength(6);
      expect(first.next_cursor).toBe('s810-offset-6');
      const second = listResponse(scenario, `?limit=6&cursor=${first.next_cursor}`);
      expect(second.items).toHaveLength(6);
      const third = listResponse(scenario, `?limit=6&cursor=${second.next_cursor}`);
      expect(third.items).toHaveLength(3);
      expect(third.next_cursor).toBeNull();
      const ids = [...first.items, ...second.items, ...third.items].map((row) => row.script_id);
      expect(new Set(ids).size).toBe(NAMED_SPECS.length);
      expect(listResponse(scenario, '?limit=100').items).toHaveLength(NAMED_SPECS.length);
    });

    it('reaches empty, two-pages, repeated-cursor and 100-row variants', () => {
      expect(listResponse(scenario, '', 'empty').items).toEqual([]);
      const p1 = listResponse(scenario, '', 'two-pages');
      expect(p1.items).toHaveLength(4);
      const p2 = listResponse(scenario, `?cursor=${p1.next_cursor}`, 'two-pages');
      expect(p2.items).toHaveLength(4);
      expect(p2.next_cursor).toBeNull();
      expect(new Set([...p1.items, ...p2.items].map((row) => row.script_id)).size).toBe(8);

      const r1 = listResponse(scenario, '', 'repeated-cursor');
      expect(r1.items).toHaveLength(4);
      expect(r1.next_cursor).toBe('s810-offset-4');
      const r2 = listResponse(scenario, `?cursor=${r1.next_cursor}`, 'repeated-cursor');
      expect(r2.items).toHaveLength(2);
      expect(r2.next_cursor).toBe('s810-offset-4');

      const h1 = listResponse(scenario, '', 'hundred');
      expect(h1.items).toHaveLength(20);
      expect(h1.next_cursor).toBe('s810-offset-20');
      const h100 = listResponse(scenario, '?limit=100', 'hundred');
      expect(h100.items).toHaveLength(100);
      expect(h100.next_cursor).toBeNull();
      expect(h100.items.map((row) => row.script_id)).toEqual(FILLER_SPECS.map((spec) => spec.id));
      expect(FILLER_SPECS).toHaveLength(100);
    });
  });

  describe('detail, content and testability', () => {
    it('answers detail with ETag = version, steps, runs and the approved revision', () => {
      const { body, etag } = detailResponse(scenario, SCRIPT_IDS.active);
      expect(etag).toBe('"1"');
      expect(body).toMatchObject({
        script_id: SCRIPT_IDS.active,
        state: 'active',
        version: 1,
        lint_state: 'passed',
        revision: { state: 'approved' },
        stability: { signal: 'stable' },
      });
      expect(body.revision.content_hash).toBe(body.content_hash);
      expect(body.revision.approved_at).toBeDefined();
      expect(body.revision.lint_state).toBe('passed');
      expect(body.steps).toHaveLength(5);
      expect(body.steps.every((step) => step.binding_state === 'bound')).toBe(true);
      expect(body.stability.runs).toHaveLength(3);
      expect(body.stability.runs.every((run) => run.outcome === 'green')).toBe(true);
    });

    it('carries retired_at and retire_reason and counts unbound/not_applicable steps', () => {
      const retired = detailResponse(scenario, SCRIPT_IDS.retired).body;
      expect(retired.retired_at).toBeDefined();
      expect(retired.retire_reason).toBe('superseded');
      expect(retired.activated_at).toBeUndefined();
      const unbound = detailResponse(scenario, SCRIPT_IDS.unbound).body;
      expect(unbound.steps.filter((step) => step.binding_state === 'unbound')).toHaveLength(2);
      expect(unbound.revision).toEqual({ state: 'none' });
      const long = detailResponse(scenario, SCRIPT_IDS.long).body;
      expect(long.steps).toHaveLength(200);
      expect(long.steps.filter((step) => step.binding_state === 'not_applicable')).toHaveLength(2);
      expect(long.steps.filter((step) => step.binding_state === 'bound')).toHaveLength(198);
    });

    it('serves content with the same ETag and no-store, hostile text intact', () => {
      const detailEntry = entryOf(scenario, `${SCRIPTS}/${SCRIPT_IDS.active}`);
      const detail = bodyOf<GeneratedScriptDetailDto>(detailEntry);
      const contentEntry = entryOf(scenario, `${SCRIPTS}/${SCRIPT_IDS.active}/content`);
      const content = bodyOf<GeneratedScriptContentDto>(contentEntry);
      expect(contentEntry.document.headers['ETag']).toBe(detailEntry.document.headers['ETag']);
      expect(contentEntry.document.headers['Cache-Control']).toBe('no-store');
      expect(content.content_hash).toBe(detail.content_hash);
      expect(content.content).toContain("import { test, expect } from '@playwright/test';");

      const hostileEntry = entryOf(scenario, `${SCRIPTS}/${SCRIPT_IDS.hostile}/content`);
      const hostile = bodyOf<GeneratedScriptContentDto>(hostileEntry);
      expect(hostile.content).toBe(HOSTILE_CONTENT);
      expect(hostile.content).toContain('<script>');
      expect(hostile.content.split('\n').some((line) => line.length >= 5000)).toBe(true);
      expect(hostile.content).toContain('\u202E');
      expect(hostile.content).toContain('\u200B');
      const longContent = bodyOf<GeneratedScriptContentDto>(
        entryOf(scenario, `${SCRIPTS}/${SCRIPT_IDS.long}/content`),
      );
      expect(longContent.content.split('\n').length).toBeGreaterThan(200);
    });

    it('answers unknown ids with undefined and unknown variants with undefined', () => {
      const missing = '018f0000-0000-7000-8000-00000000ffff';
      expect(call(scenario, 'GET', `${SCRIPTS}/${missing}`)).toBeUndefined();
      expect(call(scenario, 'GET', `${SCRIPTS}/${missing}/content`)).toBeUndefined();
      expect(
        call(scenario, 'POST', `${SCRIPTS}/${missing}/approve`, {
          body: { content_hash: 'sha256:' + '0'.repeat(64) },
          headers: { 'If-Match': '"1"', 'Idempotency-Key': 'key-missing' },
        }),
      ).toBeUndefined();
      expect(
        call(scenario, 'GET', SCRIPTS, { variant: { listGeneratedScripts: 'bogus' } }),
      ).toBeUndefined();
      expect(
        call(scenario, 'GET', `${SCRIPTS}/${SCRIPT_IDS.ready}`, {
          variant: { getGeneratedScript: 'two-pages' },
        }),
      ).toBeUndefined();
      expect(
        call(scenario, 'GET', `${SCRIPTS}/${SCRIPT_IDS.ready}/content`, {
          variant: { getGeneratedScriptContent: 'bogus' },
        }),
      ).toBeUndefined();
      expect(
        call(scenario, 'GET', `/projects/${PROJECT}/testability`, {
          variant: { getProjectTestability: 'bogus' },
        }),
      ).toBeUndefined();
    });

    it('answers testability: 72 measured, null no_evidence, and never measured', () => {
      const measured = bodyOf<ProjectTestabilityDto>(
        entryOf(scenario, `/projects/${PROJECT}/testability`),
      );
      expect(measured.score).toBe(72);
      expect(measured.measured_at).toBeDefined();
      expect(measured.formula_version).toBe(1);
      expect(measured.evidence_counts.bound).toBeGreaterThan(0);
      const noEvidence = bodyOf<ProjectTestabilityDto>(
        call(scenario, 'GET', `/projects/${PROJECT}/testability`, {
          variant: { getProjectTestability: 'no-evidence' },
        }),
      );
      expect(noEvidence.score).toBeNull();
      expect(noEvidence.unavailable_reason).toBe('no_evidence');
      expect(noEvidence.measured_at).toBeDefined();
      const never = bodyOf<ProjectTestabilityDto>(
        call(scenario, 'GET', `/projects/${PROJECT}/testability`, {
          variant: { getProjectTestability: 'never-measured' },
        }),
      );
      expect(never.score).toBeNull();
      expect(never.unavailable_reason).toBe('no_evidence');
      expect('measured_at' in never).toBe(false);
    });
  });

  describe('shared refusals and variants', () => {
    interface Operation {
      readonly operation: string;
      readonly method: 'GET' | 'POST';
      readonly path: string;
      readonly permission: string;
    }
    const OPERATIONS: readonly Operation[] = [
      {
        operation: 'listGeneratedScripts',
        method: 'GET',
        path: SCRIPTS,
        permission: 'authoring:read',
      },
      {
        operation: 'getGeneratedScript',
        method: 'GET',
        path: `${SCRIPTS}/${SCRIPT_IDS.ready}`,
        permission: 'authoring:read',
      },
      {
        operation: 'getGeneratedScriptContent',
        method: 'GET',
        path: `${SCRIPTS}/${SCRIPT_IDS.ready}/content`,
        permission: 'authoring:read',
      },
      {
        operation: 'getProjectTestability',
        method: 'GET',
        path: `/projects/${PROJECT}/testability`,
        permission: 'authoring:read',
      },
      {
        operation: 'approveGeneratedScript',
        method: 'POST',
        path: `${SCRIPTS}/${SCRIPT_IDS.ready}/approve`,
        permission: 'script:generate',
      },
      {
        operation: 'checkGeneratedScriptStability',
        method: 'POST',
        path: `${SCRIPTS}/${SCRIPT_IDS.active}/stability-check`,
        permission: 'script:generate',
      },
      {
        operation: 'activateGeneratedScript',
        method: 'POST',
        path: `${SCRIPTS}/${SCRIPT_IDS.ready}/activate`,
        permission: 'script:generate',
      },
      {
        operation: 'retireGeneratedScript',
        method: 'POST',
        path: `${SCRIPTS}/${SCRIPT_IDS.flaky}/retire`,
        permission: 'script:generate',
      },
    ];

    it('answers 401, 403 naming the real permission, 404, 429 and 503 with request id for every operation', () => {
      const expected: readonly [string, number, string][] = [
        ['unauthorized', 401, 'unauthenticated'],
        ['forbidden', 403, 'forbidden'],
        ['not-found', 404, 'not_found'],
        ['rate-limited', 429, 'rate_limited'],
        ['unavailable', 503, 'unavailable'],
      ];
      for (const op of OPERATIONS) {
        for (const [variant, status, code] of expected) {
          const entry = call(scenario, op.method, op.path, {
            variant: { [op.operation]: variant },
            body: op.method === 'POST' ? {} : undefined,
            headers: { 'X-Request-Id': REQUEST_ID },
          });
          expect(statusOf(entry)).toBe(status);
          const error = errorOf(entry);
          expect(error.code).toBe(code);
          expect(error.request_id).toBe(REQUEST_ID);
          expect(entry?.document.headers['X-Request-Id']).toBe(REQUEST_ID);
          if (status === 403) {
            expect(error.message).toContain(op.permission);
            const other = op.permission === 'authoring:read' ? 'script:generate' : 'authoring:read';
            expect(error.message).not.toContain(other);
          }
          if (status === 429) expect(entry?.document.headers['Retry-After']).toBe('30');
          if (status === 503) expect(entry?.document.headers['Retry-After']).toBe('15');
        }
        expect(
          call(scenario, op.method, op.path, {
            variant: { [op.operation]: 'bogus' },
            body: op.method === 'POST' ? {} : undefined,
          }),
        ).toBeUndefined();
      }
    });

    it('answers 412 precondition-failed by variant on approve and activate only', () => {
      const writes = OPERATIONS.filter(
        (entry) =>
          entry.operation === 'approveGeneratedScript' ||
          entry.operation === 'activateGeneratedScript',
      );
      for (const op of writes) {
        const entry = call(scenario, op.method, op.path, {
          variant: { [op.operation]: 'precondition-failed' },
          body: {},
          headers: { 'Idempotency-Key': 'key-precondition', 'If-Match': '"1"' },
        });
        expect(statusOf(entry)).toBe(412);
        expect(errorOf(entry)).toMatchObject({
          code: 'precondition_failed',
          details: [{ path: '/version', reason: '1' }],
        });
      }
      expect(
        call(scenario, 'GET', `${SCRIPTS}/${SCRIPT_IDS.ready}`, {
          variant: { getGeneratedScript: 'precondition-failed' },
        }),
      ).toBeUndefined();
    });
  });
});
