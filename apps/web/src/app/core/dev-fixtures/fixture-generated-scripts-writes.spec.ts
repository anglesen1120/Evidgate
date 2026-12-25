import type {
  ApproveGeneratedScriptResponse,
  ScriptStabilityCheckResponse,
  ScriptStateResponse,
} from '@evidgate/sdk';
import { SCRIPT_IDS } from './fixture-generated-scripts-corpus';
import { scriptSpecOf } from './fixture-generated-scripts-filler';
import { GeneratedScriptsFixtureScenario } from './fixture-generated-scripts';
import {
  bodyOf,
  detailResponse,
  errorOf,
  resetWriteKeys,
  statusOf,
  write,
} from './fixture-generated-scripts.test-support';

describe('Generated-scripts fixture writes', () => {
  let scenario: GeneratedScriptsFixtureScenario;

  beforeEach(() => {
    scenario = new GeneratedScriptsFixtureScenario();
    resetWriteKeys();
  });

  describe('approveGeneratedScript', () => {
    it('approves a clean draft: 201, revision readable on re-read, script stays draft', () => {
      const before = detailResponse(scenario, SCRIPT_IDS.ready);
      const entry = write(scenario, SCRIPT_IDS.ready, 'approve');
      expect(statusOf(entry)).toBe(201);
      const answer = bodyOf<ApproveGeneratedScriptResponse>(entry);
      expect(answer).toMatchObject({
        script_id: SCRIPT_IDS.ready,
        content_hash: before.body.content_hash,
        lint_state: 'passed',
        approved_by: 'user:018f0000-0000-7000-8000-000000000001',
      });
      expect(answer.revision_id.length).toBeGreaterThan(0);
      const after = detailResponse(scenario, SCRIPT_IDS.ready);
      expect(after.body.state).toBe('draft');
      expect(after.etag).toBe(before.etag);
      expect(after.body.revision.state).toBe('approved');
      expect(after.body.revision.content_hash).toBe(before.body.content_hash);
      expect(after.body.revision.approved_at).toBe(answer.approved_at);
      expect(after.body.revision.lint_state).toBe('passed');
    });

    it('accepts a JSON text body from the browser client', () => {
      const spec = scriptSpecOf(SCRIPT_IDS.ready);
      if (spec === undefined) throw new Error('no ready spec');
      const entry = write(scenario, SCRIPT_IDS.ready, 'approve', {
        body: JSON.stringify({ content_hash: spec.contentHash }),
      });
      expect(statusOf(entry)).toBe(201);
      const malformed = write(scenario, SCRIPT_IDS.ready, 'approve', { body: '{not json' });
      expect(statusOf(malformed)).toBe(422);
      expect(errorOf(malformed).details?.[0]?.reason).toBe('required');
      const wrong = write(scenario, SCRIPT_IDS.ready, 'approve', {
        body: JSON.stringify({ content_hash: 'sha256:' + '2'.repeat(64) }),
      });
      expect(statusOf(wrong)).toBe(422);
      expect(errorOf(wrong).details?.[0]?.reason).toBe('hash_mismatch');
    });

    it('approves a script whose lint was unavailable and records that lint state', () => {
      const entry = write(scenario, SCRIPT_IDS.lintUnavailable, 'approve');
      expect(statusOf(entry)).toBe(201);
      expect(bodyOf<ApproveGeneratedScriptResponse>(entry).lint_state).toBe('unavailable');
      expect(detailResponse(scenario, SCRIPT_IDS.lintUnavailable).body.revision.lint_state).toBe(
        'unavailable',
      );
    });

    it('refuses a wrong content_hash with 422 /content_hash hash_mismatch and changes nothing', () => {
      const entry = write(scenario, SCRIPT_IDS.ready, 'approve', {
        hash: 'sha256:' + '0'.repeat(64),
      });
      expect(statusOf(entry)).toBe(422);
      expect(errorOf(entry)).toMatchObject({
        code: 'request_invalid',
        details: [{ path: '/content_hash', reason: 'hash_mismatch' }],
      });
      expect(detailResponse(scenario, SCRIPT_IDS.ready).body.revision.state).toBe('none');
      const malformed = write(scenario, SCRIPT_IDS.ready, 'approve', { body: {} });
      expect(statusOf(malformed)).toBe(422);
      expect(errorOf(malformed).details?.[0]?.reason).toBe('required');
    });

    it('refuses a stale If-Match with 412 naming the version, missing headers with 422/400', () => {
      const stale = write(scenario, SCRIPT_IDS.ready, 'approve', { etag: '"9"' });
      expect(statusOf(stale)).toBe(412);
      expect(errorOf(stale)).toMatchObject({
        code: 'precondition_failed',
        details: [{ path: '/version', reason: '1' }],
      });
      expect(detailResponse(scenario, SCRIPT_IDS.ready).body.revision.state).toBe('none');
      const missingEtag = write(scenario, SCRIPT_IDS.ready, 'approve', { etag: null });
      expect(statusOf(missingEtag)).toBe(422);
      const missingKey = write(scenario, SCRIPT_IDS.ready, 'approve', { key: null });
      expect(statusOf(missingKey)).toBe(400);
      expect(errorOf(missingKey).code).toBe('request_invalid');
    });

    it('refuses 409 invalid_transition with each real reason by script id', () => {
      const cases: readonly [string, string][] = [
        [SCRIPT_IDS.unbound, 'unbound_steps'],
        [SCRIPT_IDS.lintFailed, 'lint_failed'],
        [SCRIPT_IDS.caseNotApproved, 'case_not_approved'],
        [SCRIPT_IDS.retired, 'script_retired'],
      ];
      for (const [id, reason] of cases) {
        const entry = write(scenario, id, 'approve');
        expect(statusOf(entry)).toBe(409);
        expect(errorOf(entry).code).toBe('invalid_transition');
        expect(errorOf(entry).details?.[0]?.reason).toBe(reason);
      }
    });

    it('reaches each 409 reason by variant too, and 422 hash_mismatch by variant', () => {
      const cases: readonly [string, string][] = [
        ['script-retired', 'script_retired'],
        ['unbound-steps', 'unbound_steps'],
        ['lint-failed', 'lint_failed'],
        ['case-not-approved', 'case_not_approved'],
      ];
      for (const [variant, reason] of cases) {
        const entry = write(scenario, SCRIPT_IDS.ready, 'approve', {
          variant: { approveGeneratedScript: variant },
        });
        expect(statusOf(entry)).toBe(409);
        expect(errorOf(entry).details?.[0]?.reason).toBe(reason);
      }
      const mismatch = write(scenario, SCRIPT_IDS.ready, 'approve', {
        variant: { approveGeneratedScript: 'hash-mismatch' },
      });
      expect(statusOf(mismatch)).toBe(422);
      expect(errorOf(mismatch).details?.[0]?.reason).toBe('hash_mismatch');
    });

    it('answers 200 with the existing revision when one is already approved', () => {
      const before = detailResponse(scenario, SCRIPT_IDS.approved).body.revision.approved_at;
      const entry = write(scenario, SCRIPT_IDS.approved, 'approve');
      expect(statusOf(entry)).toBe(200);
      expect(bodyOf<ApproveGeneratedScriptResponse>(entry).approved_at).toBe(before);
    });

    it('replays an identical Idempotency-Key and refuses a different request under it', () => {
      const first = write(scenario, SCRIPT_IDS.ready, 'approve', { key: 'key-replay' });
      expect(statusOf(first)).toBe(201);
      const second = write(scenario, SCRIPT_IDS.ready, 'approve', { key: 'key-replay' });
      expect(statusOf(second)).toBe(201);
      expect(bodyOf<ApproveGeneratedScriptResponse>(second)).toEqual(
        bodyOf<ApproveGeneratedScriptResponse>(first),
      );
      const different = write(scenario, SCRIPT_IDS.ready, 'approve', {
        key: 'key-replay',
        hash: 'sha256:' + '1'.repeat(64),
      });
      expect(statusOf(different)).toBe(409);
      expect(errorOf(different).code).toBe('idempotency_conflict');
      const forced = write(scenario, SCRIPT_IDS.ready, 'approve', {
        variant: { approveGeneratedScript: 'idempotency-conflict' },
      });
      expect(statusOf(forced)).toBe(409);
      expect(errorOf(forced).code).toBe('idempotency_conflict');
    });

    it('drops the answer for lost, lost-before-commit and lost-always outcomes', () => {
      const lost = write(scenario, SCRIPT_IDS.ready, 'approve', {
        variant: { approveGeneratedScript: 'lost' },
        key: 'key-lost',
      });
      expect(statusOf(lost)).toBe(0);
      expect(detailResponse(scenario, SCRIPT_IDS.ready).body.revision.state).toBe('approved');
      const replay = write(scenario, SCRIPT_IDS.ready, 'approve', { key: 'key-lost' });
      expect(statusOf(replay)).toBe(201);

      const beforeCommit = write(scenario, SCRIPT_IDS.lintUnavailable, 'approve', {
        variant: { approveGeneratedScript: 'lost-before-commit' },
        key: 'key-before',
      });
      expect(statusOf(beforeCommit)).toBe(0);
      expect(detailResponse(scenario, SCRIPT_IDS.lintUnavailable).body.revision.state).toBe('none');
      const committed = write(scenario, SCRIPT_IDS.lintUnavailable, 'approve', {
        variant: { approveGeneratedScript: 'lost-always' },
        key: 'key-before',
      });
      expect(statusOf(committed)).toBe(0);
      expect(detailResponse(scenario, SCRIPT_IDS.lintUnavailable).body.revision.state).toBe(
        'approved',
      );
      const again = write(scenario, SCRIPT_IDS.lintUnavailable, 'approve', {
        variant: { approveGeneratedScript: 'lost-always' },
        key: 'key-before',
      });
      expect(statusOf(again)).toBe(0);
    });
  });

  describe('checkGeneratedScriptStability, activateGeneratedScript and retireGeneratedScript', () => {
    it('answers stability-check for the state, signal and runs and promotes a stable draft', () => {
      const active = bodyOf<ScriptStabilityCheckResponse>(
        write(scenario, SCRIPT_IDS.active, 'stability-check'),
      );
      expect(active).toMatchObject({ state: 'active', changed: false, signal: 'stable' });
      expect(active.runs).toHaveLength(3);
      const retired = bodyOf<ScriptStabilityCheckResponse>(
        write(scenario, SCRIPT_IDS.retired, 'stability-check'),
      );
      expect(retired).toMatchObject({ state: 'retired', changed: false });
      const missingKey = write(scenario, SCRIPT_IDS.activatable, 'stability-check', {
        key: null,
      });
      expect(statusOf(missingKey)).toBe(400);
      const promoted = bodyOf<ScriptStabilityCheckResponse>(
        write(scenario, SCRIPT_IDS.activatable, 'stability-check'),
      );
      expect(promoted).toMatchObject({ state: 'active', changed: true, signal: 'stable' });
      const detail = detailResponse(scenario, SCRIPT_IDS.activatable);
      expect(detail.body.state).toBe('active');
      expect(detail.body.version).toBe(2);
      expect(detail.etag).toBe('"2"');
      expect(detail.body.activated_at).toBeDefined();
    });

    it('refuses each activation obstacle by real script and by variant', () => {
      const byId: readonly [string, string, number | undefined, number | undefined][] = [
        [SCRIPT_IDS.ready, 'approval_missing', undefined, undefined],
        [SCRIPT_IDS.approvedUnbound, 'unbound_steps', undefined, undefined],
        [SCRIPT_IDS.approved, 'no_counted_runs', undefined, undefined],
        [SCRIPT_IDS.oneGreen, 'green_runs_missing', 3, 1],
        [SCRIPT_IDS.mixed, 'green_runs_missing', 3, 1],
        [SCRIPT_IDS.flaky, 'green_runs_missing', 3, 2],
      ];
      for (const [id, reason, limit, actual] of byId) {
        const entry = write(scenario, id, 'activate');
        expect(statusOf(entry)).toBe(409);
        expect(errorOf(entry)).toMatchObject({
          code: 'stability_insufficient',
          details: [
            {
              path: '/stability',
              reason,
              ...(limit === undefined ? {} : { limit }),
              ...(actual === undefined ? {} : { actual }),
            },
          ],
        });
      }
      const byVariant: readonly [string, string][] = [
        ['approval-missing', 'approval_missing'],
        ['unbound-steps', 'unbound_steps'],
        ['no-counted-runs', 'no_counted_runs'],
        ['green-runs-missing', 'green_runs_missing'],
      ];
      for (const [variant, reason] of byVariant) {
        const entry = write(scenario, SCRIPT_IDS.ready, 'activate', {
          variant: { activateGeneratedScript: variant },
        });
        expect(statusOf(entry)).toBe(409);
        expect(errorOf(entry).details?.[0]?.reason).toBe(reason);
      }
      const forcedGreen = errorOf(
        write(scenario, SCRIPT_IDS.ready, 'activate', {
          variant: { activateGeneratedScript: 'green-runs-missing' },
        }),
      );
      expect(forcedGreen.details?.[0]).toMatchObject({ limit: 3, actual: 1 });
    });

    it('activates a stable draft: changed true, version 2, new ETag; active is unchanged', () => {
      const already = write(scenario, SCRIPT_IDS.active, 'activate');
      expect(statusOf(already)).toBe(200);
      expect(bodyOf<ScriptStateResponse>(already)).toEqual({ state: 'active', changed: false });
      const entry = write(scenario, SCRIPT_IDS.activatable, 'activate');
      expect(statusOf(entry)).toBe(200);
      expect(bodyOf<ScriptStateResponse>(entry)).toEqual({ state: 'active', changed: true });
      const detail = detailResponse(scenario, SCRIPT_IDS.activatable);
      expect(detail.body.state).toBe('active');
      expect(detail.body.version).toBe(2);
      expect(detail.etag).toBe('"2"');
      expect(detail.body.activated_at).toBeDefined();
    });

    it('refuses activate on a retired script with 409 invalid_transition, stale etag with 412', () => {
      const retired = write(scenario, SCRIPT_IDS.retired, 'activate');
      expect(statusOf(retired)).toBe(409);
      expect(errorOf(retired).code).toBe('invalid_transition');
      expect(errorOf(retired).details).toBeUndefined();
      const forced = write(scenario, SCRIPT_IDS.activatable, 'activate', {
        variant: { activateGeneratedScript: 'invalid-transition' },
      });
      expect(statusOf(forced)).toBe(409);
      const stale = write(scenario, SCRIPT_IDS.activatable, 'activate', { etag: '"9"' });
      expect(statusOf(stale)).toBe(412);
      expect(errorOf(stale)).toMatchObject({
        code: 'precondition_failed',
        details: [{ path: '/version', reason: '1' }],
      });
      expect(detailResponse(scenario, SCRIPT_IDS.activatable).body.state).toBe('draft');
    });

    it('retires a flaky script from a JSON text body and refuses draft/active', () => {
      const textBody = write(scenario, SCRIPT_IDS.retired, 'retire', {
        body: JSON.stringify({ reason: 'withdrawn' }),
      });
      expect(statusOf(textBody)).toBe(200);
      for (const id of [SCRIPT_IDS.ready, SCRIPT_IDS.active]) {
        const entry = write(scenario, id, 'retire');
        expect(statusOf(entry)).toBe(409);
        expect(errorOf(entry).code).toBe('invalid_transition');
      }
      const forced = write(scenario, SCRIPT_IDS.flaky, 'retire', {
        variant: { retireGeneratedScript: 'invalid-transition' },
      });
      expect(statusOf(forced)).toBe(409);
      const entry = write(scenario, SCRIPT_IDS.flaky, 'retire', {
        reason: 'withdrawn',
        key: 'key-retire',
      });
      expect(statusOf(entry)).toBe(200);
      expect(bodyOf<ScriptStateResponse>(entry)).toEqual({ state: 'retired', changed: true });
      const detail = detailResponse(scenario, SCRIPT_IDS.flaky);
      expect(detail.body.state).toBe('retired');
      expect(detail.body.retired_at).toBeDefined();
      expect(detail.body.retire_reason).toBe('withdrawn');
      expect(detail.body.version).toBe(2);
      expect(detail.etag).toBe('"2"');
      const again = write(scenario, SCRIPT_IDS.flaky, 'retire', { reason: 'withdrawn' });
      expect(bodyOf<ScriptStateResponse>(again)).toEqual({ state: 'retired', changed: false });
      const replayMismatch = write(scenario, SCRIPT_IDS.flaky, 'retire', {
        reason: 'superseded',
        key: 'key-retire',
      });
      expect(statusOf(replayMismatch)).toBe(409);
      expect(errorOf(replayMismatch).code).toBe('idempotency_conflict');
      const badReason = write(scenario, SCRIPT_IDS.flaky, 'retire', { reason: 'bogus' });
      expect(statusOf(badReason)).toBe(422);
    });

    it('keeps a retired script retired through check, activate and approve', () => {
      const check = bodyOf<ScriptStabilityCheckResponse>(
        write(scenario, SCRIPT_IDS.retired, 'stability-check'),
      );
      expect(check.state).toBe('retired');
      expect(statusOf(write(scenario, SCRIPT_IDS.retired, 'approve'))).toBe(409);
      expect(statusOf(write(scenario, SCRIPT_IDS.retired, 'activate'))).toBe(409);
      const detail = detailResponse(scenario, SCRIPT_IDS.retired);
      expect(detail.body.state).toBe('retired');
      expect(detail.body.revision.state).toBe('none');
    });
  });
});
