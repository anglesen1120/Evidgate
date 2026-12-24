// The tracker filing fixture scenario, part 2: create states (created, linked, link_failed,
// unknown, reserved, refused reasons), every create error code with Retry-After, the lost answer
// replayed with the same key, already_filed semantics, getTrackerIssue and listTrackerBugs.
import { TestBed } from '@angular/core/testing';
import { listTrackerBugs } from '@evidgate/sdk';
import { filingRefusalOf } from '../data/tracker-filing-refusal';
import {
  expectValid,
  filingError,
  filingRefusal,
  JIRA_ID,
  jiraBody,
  LINEAR_ID,
  previewOf,
  setup,
} from './fixture-filing.support';

describe('tracker filing fixture scenario', () => {
  afterEach(() => TestBed.resetTestingModule());

  describe('createTrackerIssue, getTrackerIssue and listTrackerBugs', () => {
    it('creates a Jira issue, stays idempotent per key and source, and serves no URL for it', async () => {
      const { filing, gateway, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const { body, hash } = await previewOf(filing, JIRA_ID);
      const created = await filing.create('p1', body, hash, 'key-1');
      expectValid('createTrackerIssue', created);
      expect(created.state).toBe('created');
      expect(created.already_filed).toBe(false);
      expect(created.issue_key).toMatch(/^PAY-\d+$/);
      expect(created.tracker_item_id).toMatch(/^[0-9a-f-]{36}$/);

      const replay = await filing.create('p1', body, hash, 'key-1');
      expect(replay.id).toBe(created.id);
      expect(replay.already_filed).toBe(true);
      expect(replay.state).toBe('created');

      const otherKey = await filing.create('p1', body, hash, 'key-2');
      expect(otherKey.id).toBe(created.id);
      expect(otherKey.already_filed).toBe(true);

      const conflicting = await filingError(filing.create('p1', body, 'sha256:other', 'key-1'));
      expect(conflicting.error.status).toBe(409);
      expect(conflicting.error.code).toBe('idempotency_conflict');

      const read = await filing.read('p1', created.id);
      expectValid('getTrackerIssue', read);
      expect(read.state).toBe('created');
      expect('already_filed' in read).toBe(false);

      const page = await gateway.call((client) =>
        listTrackerBugs({ client, path: { p: 'p1' }, query: { q: created.issue_key ?? '' } }),
      );
      expectValid('listTrackerBugs', page);
      expect(page.items).toHaveLength(1);
      expect(page.items[0]?.key).toBe(created.issue_key);
      expect(page.items[0]?.url).toBeNull();
      expect(
        await filing.issueUrl('p1', created.issue_key ?? '', created.tracker_item_id),
      ).toBeNull();
      // The seeded corpus still answers a key this scenario did not create.
      expect(await filing.issueUrl('p1', 'PAY-481', '018f0000-0000-7000-8000-0000000072a1')).toBe(
        'https://acme.atlassian.net/browse/PAY-481',
      );
    });

    it('resolves a created Linear key to its https issue URL', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'linear-active,linear-filing');
      const { body, hash } = await previewOf(filing, LINEAR_ID);
      const created = await filing.create('p1', body, hash, 'lin-1');
      expectValid('createTrackerIssue', created);
      expect(created.state).toBe('created');
      expect(created.issue_key).toMatch(/^WEB-\d+$/);
      expect(await filing.issueUrl('p1', created.issue_key ?? '', created.tracker_item_id)).toBe(
        `https://linear.app/evidgate/issue/${created.issue_key ?? ''}`,
      );
    });

    it('answers already_filed on the create answer only when the filing existed before', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      toggles.setVariant('createTrackerIssue', 'already-filed');
      const { body, hash } = await previewOf(filing, JIRA_ID);
      const created = await filing.create('p1', body, hash, 'af-1');
      expect(created.already_filed).toBe(true);
      expect(created.state).toBe('created');
      const read = await filing.read('p1', created.id);
      expect('already_filed' in read).toBe(false);
    });

    it('walks linked, link_failed, unknown and reserved through create and read', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');

      const prepare = (project: string, variant: string) => {
        toggles.setVariant('createTrackerIssue', variant);
        return previewOf(filing, JIRA_ID, project);
      };

      let prepared = await prepare('p-linked', 'linked');
      const linked = await filing.create('p-linked', prepared.body, prepared.hash, 'linked-1');
      expect(linked.state).toBe('linked');
      expect(linked.issue_key).toMatch(/^PAY-/);
      expect(linked.tracker_item_id).not.toBeNull();

      prepared = await prepare('p-lf', 'link-failed');
      const failed = await filing.create('p-lf', prepared.body, prepared.hash, 'lf-1');
      expect(failed.state).toBe('link_failed');
      expect(failed.issue_key).toMatch(/^PAY-/);
      expect(failed.tracker_item_id).toBeNull();
      expect((await filing.read('p-lf', failed.id)).state).toBe('link_failed');
      const finished = await filing.create('p-lf', prepared.body, prepared.hash, 'lf-1');
      expect(finished.id).toBe(failed.id);
      expect(finished.state).toBe('linked');
      expect(finished.tracker_item_id).not.toBeNull();
      expect(finished.already_filed).toBe(true);

      prepared = await prepare('p-unk', 'unknown');
      const unknown = await filing.create('p-unk', prepared.body, prepared.hash, 'unk-1');
      expect(unknown.state).toBe('unknown');
      expect(unknown.issue_key).toBeNull();
      expect((await filing.read('p-unk', unknown.id)).state).toBe('unknown');
      const reconciled = await filing.create('p-unk', prepared.body, prepared.hash, 'unk-1');
      expect(reconciled.id).toBe(unknown.id);
      expect(reconciled.state).toBe('created');
      expect(reconciled.issue_key).toMatch(/^PAY-/);
      expect(reconciled.already_filed).toBe(true);

      prepared = await prepare('p-stuck', 'unknown-stuck');
      const stuck = await filing.create('p-stuck', prepared.body, prepared.hash, 'unk-2');
      expect(stuck.state).toBe('unknown');
      expect((await filing.create('p-stuck', prepared.body, prepared.hash, 'unk-2')).state).toBe(
        'unknown',
      );

      prepared = await prepare('p-res', 'reserved');
      const reserved = await filing.create('p-res', prepared.body, prepared.hash, 'res-1');
      expect(reserved.state).toBe('reserved');
      expect(reserved.issue_key).toBeNull();
      expect((await filing.read('p-res', reserved.id)).state).toBe('reserved');
      const settled = await filing.read('p-res', reserved.id);
      expect(settled.state).toBe('created');
      expect(settled.issue_key).toMatch(/^PAY-/);

      prepared = await prepare('p-res-stuck', 'reserved-stuck');
      const stillReserved = await filing.create(
        'p-res-stuck',
        prepared.body,
        prepared.hash,
        'res-2',
      );
      expect((await filing.read('p-res-stuck', stillReserved.id)).state).toBe('reserved');
      expect((await filing.read('p-res-stuck', stillReserved.id)).state).toBe('reserved');

      prepared = await prepare('p-res-exp', 'reserved-expired');
      const expired = await filing.create('p-res-exp', prepared.body, prepared.hash, 'res-3');
      expect(expired.state).toBe('reserved');
      expect((await filing.read('p-res-exp', expired.id)).state).toBe('unknown');

      prepared = await prepare('p-res-get', 'reserved');
      const fresh = await filing.create('p-res-get', prepared.body, prepared.hash, 'res-4');
      toggles.setVariant('getTrackerIssue', 'expired');
      expect((await filing.read('p-res-get', fresh.id)).state).toBe('unknown');
      toggles.setVariant('getTrackerIssue', 'ok');
    });

    it('answers every refused reason, frees the source, and reads it back as refused', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const { body, hash } = await previewOf(filing, JIRA_ID);
      const reasons: [string, string][] = [
        ['refused', 'provider_refused'],
        ['refused-provider-refused', 'provider_refused'],
        ['refused-write-disabled', 'write_disabled'],
        ['refused-token-unavailable', 'token_unavailable'],
        ['refused-preview-changed', 'preview_changed'],
        ['refused-source-not-failed', 'source_not_failed'],
      ];
      let round = 0;
      for (const [variant, reason] of reasons) {
        round += 1;
        toggles.setVariant('createTrackerIssue', variant);
        const answer = await filing.create('p1', body, hash, 'refused-' + round);
        expectValid('createTrackerIssue', answer);
        expect(answer.state, variant).toBe('refused');
        expect(answer.refusal_reason, variant).toBe(reason);
        expect(answer.issue_key).toBeNull();
        expect(answer.tracker_item_id).toBeNull();
        expect(answer.already_filed).toBe(false);
        const read = await filing.read('p1', answer.id);
        expect(read.state).toBe('refused');
        expect(read.refusal_reason).toBe(reason);
      }
      toggles.setVariant('createTrackerIssue', 'ok');
      const after = await filing.create('p1', body, hash, 'after-refusal');
      expect(after.state).toBe('created');
      expect(after.already_filed).toBe(false);
    });

    it('loses the answer once on `lost`, then answers the same key as already filed', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const { body, hash } = await previewOf(filing, JIRA_ID);
      toggles.setVariant('createTrackerIssue', 'lost');
      expect(await filingRefusal(filing.create('p1', body, hash, 'lost-1'))).toEqual({
        kind: 'lost',
      });
      const answered = await filing.create('p1', body, hash, 'lost-1');
      expectValid('createTrackerIssue', answered);
      expect(answered.state).toBe('created');
      expect(answered.already_filed).toBe(true);
      expect(answered.issue_key).toMatch(/^PAY-/);

      const always = await previewOf(filing, JIRA_ID, 'p-lost-always');
      toggles.setVariant('createTrackerIssue', 'lost-always');
      expect(
        await filingRefusal(filing.create('p-lost-always', always.body, always.hash, 'lost-2')),
      ).toEqual({ kind: 'lost' });
      expect(
        await filingRefusal(filing.create('p-lost-always', always.body, always.hash, 'lost-2')),
      ).toEqual({ kind: 'lost' });
    });

    it('refuses a stale hash, reloads the preview once when it changed, and rejects an empty key', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const { body, hash } = await previewOf(filing, JIRA_ID);
      expect(await filingRefusal(filing.create('p1', body, 'sha256:stale', 'stale-1'))).toEqual({
        kind: 'preview_changed',
      });

      toggles.setVariant('createTrackerIssue', 'preview-changed');
      expect(await filingRefusal(filing.create('p1', body, hash, 'changed-1'))).toEqual({
        kind: 'preview_changed',
      });

      toggles.setVariant('createTrackerIssue', 'preview-changed-once');
      expect(await filingRefusal(filing.create('p1', body, hash, 'changed-2'))).toEqual({
        kind: 'preview_changed',
      });
      const reloaded = await filing.preview('p1', jiraBody);
      expect(reloaded.content_hash).not.toBe(hash);
      const staleReload = { body, hash: reloaded.content_hash };
      expect(await filingRefusal(filing.create('p1', staleReload.body, hash, 'changed-3'))).toEqual(
        { kind: 'preview_changed' },
      );

      const retried = await filing.create('p1', jiraBody, reloaded.content_hash, 'changed-2');
      expectValid('createTrackerIssue', retried);
      expect(retried.state).toBe('created');

      toggles.setVariant('createTrackerIssue', 'ok');
      const emptyKey = await filingError(filing.create('p1', jiraBody, reloaded.content_hash, ''));
      expect(emptyKey.error.status).toBe(400);
      expect(emptyKey.error.code).toBe('request_invalid');
    });

    it('answers every create error code with the right status, classification and Retry-After', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const { body, hash } = await previewOf(filing, JIRA_ID);
      const cases: [string, number, string, string, number | null][] = [
        ['write-disabled', 409, 'tracker_write_disabled', 'write_disabled', null],
        ['reauth-required', 409, 'tracker_reauth_required', 'reauth_required', null],
        ['target-missing', 409, 'tracker_target_missing', 'target_missing', null],
        ['provider-unavailable', 409, 'tracker_provider_unavailable', 'provider_unavailable', null],
        ['not-failed', 422, 'tracker_source_not_failed', 'not_failed', null],
        ['superseded', 422, 'tracker_source_superseded', 'superseded', null],
        ['content-refused', 422, 'tracker_content_refused', 'content_refused', null],
        ['bad-key', 400, 'request_invalid', 'other', null],
        ['not-found', 404, 'not_found', 'not_found', null],
        ['payload-too-large', 413, 'payload_too_large', 'too_large', null],
        ['forbidden', 403, 'forbidden', 'forbidden', null],
        ['unauthorized', 401, 'unauthenticated', 'unauthorized', null],
        ['rate-limited', 429, 'rate_limited', 'throttled', 3],
        ['throttled-30', 429, 'rate_limited', 'throttled', 30],
        ['throttled-1', 429, 'rate_limited', 'throttled', 1],
        ['quota-exceeded', 429, 'quota_exceeded', 'throttled', 30],
        ['unavailable', 503, 'unavailable', 'lost', null],
        ['internal', 500, 'internal_error', 'lost', null],
        ['unknown-code', 409, 'tracker_unexpected_failure', 'other', null],
      ];
      for (const [variant, status, code, kind, retryAfter] of cases) {
        toggles.setVariant('createTrackerIssue', variant);
        const error = await filingError(filing.create('p1', body, hash, 'err-' + variant));
        expect(error.error.status, variant).toBe(status);
        expect(error.error.code, variant).toBe(code);
        const refusal = filingRefusalOf(error);
        if (refusal === null) throw new Error('expected a filing refusal for ' + variant);
        expect(refusal.kind, variant).toBe(kind);
        if (refusal.kind === 'throttled') {
          expect(refusal.retryAfterSeconds, variant).toBe(retryAfter);
        }
        if (refusal.kind === 'other') {
          expect(typeof refusal.requestId, variant).toBe('string');
        }
      }
      toggles.setVariant('createTrackerIssue', 'ok');
    });

    it('answers undefined for ids the scenario never issued', async () => {
      const { filing } = setup();
      const error = await filingError(filing.read('p1', 'no-such-operation'));
      expect(error.error.status).toBe(501);
      expect(error.error.code).toBe('fixture_not_found');
    });
  });
});
