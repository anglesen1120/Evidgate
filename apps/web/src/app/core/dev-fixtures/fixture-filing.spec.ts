// The tracker filing fixture scenario, part 1: connection capability variants, write consent and
// withdrawal, and the Jira ADF / Linear markdown previews (bidi/control, markup and ~10 kB).
import { TestBed } from '@angular/core/testing';
import { recordManualResult } from '@evidgate/sdk';
import { trackerConsentUrl } from '../data/tracker-consent-url';
import { RUN_OPEN, runCaseId } from './fixture-manual-run-seed';
import {
  adfNodes,
  FAILED_ATTEMPT_KEY,
  filingRefusal,
  jiraBody,
  JIRA_ID,
  LINEAR_ID,
  manualSource,
  PASSED_MANUAL_ID,
  PASSED_ONLY_KEY,
  expectValid,
  refusalKind,
  setup,
  TIMED_OUT_KEY,
} from './fixture-filing.support';

describe('tracker filing fixture scenario', () => {
  afterEach(() => TestBed.resetTestingModule());

  describe('connection capability variants', () => {
    it('defaults to one read-only active Jira connection', async () => {
      const { tracker, toggles } = setup();
      const seeded = await tracker.listConnections('p1');
      expect(
        seeded.items.map((item) => [item.provider, item.state, item.capabilities.create_issue]),
      ).toEqual([['jira_cloud', 'active', false]]);
      expectValid('listTrackerConnections', seeded);

      toggles.setVariant('listTrackerConnections', 'jira-active,linear-active');
      const both = await tracker.listConnections('p1');
      expect(both.items.map((item) => item.capabilities.create_issue)).toEqual([false, false]);
    });

    it('selects none, one or two connections that may file', async () => {
      const { tracker, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,linear-active,jira-may-file');
      const one = await tracker.listConnections('p1');
      expect(one.items.map((item) => [item.provider, item.capabilities.create_issue])).toEqual([
        ['jira_cloud', true],
        ['linear', false],
      ]);

      toggles.setVariant('listTrackerConnections', 'jira-active,linear-active,linear-create-issue');
      const other = await tracker.listConnections('p1');
      expect(other.items.map((item) => item.capabilities.create_issue)).toEqual([false, true]);

      toggles.setVariant('listTrackerConnections', 'jira-active,linear-active,filing');
      const both = await tracker.listConnections('p1');
      expect(both.items.map((item) => item.capabilities.create_issue)).toEqual([true, true]);

      toggles.setVariant('listTrackerConnections', 'jira-active,linear-active,jira-read-only');
      const none = await tracker.listConnections('p1');
      expect(none.items.map((item) => item.capabilities.create_issue)).toEqual([false, false]);

      toggles.setVariant('listTrackerConnections', 'empty,linear-filing');
      expect((await tracker.listConnections('p1')).items).toEqual([]);
    });
  });

  describe('authorizeTrackerWrite and withdrawTrackerWrite', () => {
    it('answers a consent URL that enables issue creation on the next connection list', async () => {
      const { tracker, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const answer = await tracker.authorizeWrite('p1', JIRA_ID, 'jira_cloud');
      expect(answer.authorizationUrl).not.toBeNull();
      expect(trackerConsentUrl('jira_cloud', answer.authorizationUrl ?? '')).toBe(
        answer.authorizationUrl,
      );
      expect(answer.expiresAt).toMatch(/^\d{4}-\d{2}-\d{2}T/);

      const listed = await tracker.listConnections('p1');
      expect(listed.items[0]?.capabilities.create_issue).toBe(true);
      expect(listed.items[0]?.granted_scopes).toContain('write:jira-work');
      expectValid('listTrackerConnections', listed);
    });

    it('answers a Linear consent URL on the Linear host', async () => {
      const { tracker, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'linear-active,linear-filing');
      const answer = await tracker.authorizeWrite('p1', LINEAR_ID, 'linear');
      expect(answer.authorizationUrl).not.toBeNull();
      expect(trackerConsentUrl('linear', answer.authorizationUrl ?? '')).toBe(
        answer.authorizationUrl,
      );
      const listed = await tracker.listConnections('p1');
      expect(
        listed.items.find((item) => item.provider === 'linear')?.capabilities.create_issue,
      ).toBe(true);
    });

    it('refuses an unknown or needs-reauth connection and the forced refusals', async () => {
      const { tracker, toggles } = setup();
      expect(await refusalKind(tracker.authorizeWrite('p1', 'nope', 'jira_cloud'))).toBe(
        'not_found',
      );

      toggles.setVariant('listTrackerConnections', 'jira-needs-reauth');
      expect(await refusalKind(tracker.authorizeWrite('p1', JIRA_ID, 'jira_cloud'))).toBe(
        'reauth_required',
      );

      toggles.setVariant('listTrackerConnections', 'jira-active');
      toggles.setVariant('authorizeTrackerWrite', 'provider-unavailable');
      expect(await refusalKind(tracker.authorizeWrite('p1', JIRA_ID, 'jira_cloud'))).toBe(
        'provider_unavailable',
      );

      toggles.setVariant('authorizeTrackerWrite', 'read');
      toggles.setVariant('listTrackerConnections', 'jira-active,reader');
      expect(await refusalKind(tracker.authorizeWrite('p1', JIRA_ID, 'jira_cloud'))).toBe(
        'forbidden',
      );
    });

    it('withdraws write consent: 204, needs_reauth, reads refused', async () => {
      const { tracker, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      await tracker.withdrawWrite('p1', JIRA_ID, 'withdraw-1');
      const after = await tracker.listConnections('p1');
      expect(after.items[0]?.state).toBe('needs_reauth');
      expect(after.items[0]?.capabilities.create_issue).toBe(false);
      expect(after.items[0]?.granted_scopes).toEqual([]);
      expect(await refusalKind(tracker.listResources('p1', JIRA_ID))).toBe('reauth_required');

      toggles.setVariant('withdrawTrackerWrite', 'forbidden');
      expect(await refusalKind(tracker.withdrawWrite('p1', JIRA_ID, 'withdraw-2'))).toBe(
        'forbidden',
      );
      toggles.setVariant('withdrawTrackerWrite', 'ok');
      expect(await refusalKind(tracker.withdrawWrite('p1', 'nope', 'withdraw-3'))).toBe(
        'not_found',
      );
    });
  });

  describe('previewTrackerIssue', () => {
    it('writes a Jira ADF description from the closed node set', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const preview = await filing.preview('p1', jiraBody);
      expectValid('previewTrackerIssue', preview);
      expect(preview.provider).toBe('jira_cloud');
      expect(preview.title).toContain('MR-002');
      expect(preview.title).toContain('Add a second address to the address book');
      const nodes = adfNodes(preview.description);
      expect(nodes[0]?.type).toBe('doc');
      expect(new Set(nodes.map((node) => node.type))).toEqual(
        new Set(['doc', 'heading', 'paragraph', 'text']),
      );
      const headings = nodes.filter((node) => node.type === 'heading').map((node) => node.text);
      expect(headings).toEqual([
        'Steps',
        'Expected',
        'Test data',
        'Actual',
        'Environment',
        'Build',
      ]);
      expect(nodes.every((node) => node.type !== 'heading' || node.level === 3)).toBe(true);
    });

    it('writes Linear markdown on a Linear connection', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'linear-active,linear-filing');
      const preview = await filing.preview('p1', { connectionId: LINEAR_ID, source: manualSource });
      expectValid('previewTrackerIssue', preview);
      expect(preview.provider).toBe('linear');
      const headings = preview.description.split('\n').filter((line) => line.startsWith('### '));
      expect(new Set(headings)).toEqual(
        new Set([
          '### Steps',
          '### Expected',
          '### Test data',
          '### Actual',
          '### Environment',
          '### Build',
        ]),
      );
      expect(() => adfNodes(preview.description)).toThrow();
    });

    it('carries bidi/control characters, markup-like text and a ~10 kB body', async () => {
      const { filing, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      toggles.setVariant('previewTrackerIssue', 'bidi');
      const bidi = await filing.preview('p1', jiraBody);
      expect(bidi.title).toContain('\u202e');
      expect(bidi.description).toContain('\u2066');
      const bidiText = adfNodes(bidi.description)
        .map((node) => node.text ?? '')
        .join('\n');
      expect(bidiText).toContain('\u0007');
      expect(bidiText).toContain('\u202e');
      expectValid('previewTrackerIssue', bidi);

      toggles.setVariant('previewTrackerIssue', 'markup');
      const markup = await filing.preview('p1', jiraBody);
      expect(markup.title).toContain('<script>');
      expect(markup.description).toContain('<script>');
      expect(markup.description).toContain('javascript:');
      expectValid('previewTrackerIssue', markup);

      toggles.setVariant('previewTrackerIssue', 'large');
      const large = await filing.preview('p1', jiraBody);
      expect(large.description.length).toBeGreaterThanOrEqual(10_000);
      expectValid('previewTrackerIssue', large);
    });

    it('previews an automated attempt and refuses non-failed, superseded and unknown sources', async () => {
      const { filing, gateway, toggles } = setup();
      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      const attempt = await filing.preview('p1', {
        connectionId: JIRA_ID,
        source: { run_id: 'run-1', execution_key: FAILED_ATTEMPT_KEY, attempt_no: 1 },
      });
      expect(attempt.provider).toBe('jira_cloud');
      expect(attempt.title).toContain('79676a02');
      expectValid('previewTrackerIssue', attempt);

      const timedOut = await filing.preview('p1', {
        connectionId: JIRA_ID,
        source: { run_id: 'run-1', execution_key: TIMED_OUT_KEY, attempt_no: 1 },
      });
      expect(timedOut.title).toContain('timed_out');
      expect(
        await filingRefusal(
          filing.preview('p1', {
            connectionId: JIRA_ID,
            source: { run_id: 'run-1', execution_key: PASSED_ONLY_KEY, attempt_no: 1 },
          }),
        ),
      ).toEqual({ kind: 'not_failed' });
      expect(
        await filingRefusal(
          filing.preview('p1', {
            connectionId: JIRA_ID,
            source: { run_id: 'run-1', execution_key: FAILED_ATTEMPT_KEY, attempt_no: 2 },
          }),
        ),
      ).toEqual({ kind: 'superseded' });
      expect(
        await filingRefusal(
          filing.preview('p1', {
            connectionId: JIRA_ID,
            source: { run_id: 'run-1', execution_key: 'no-such-key', attempt_no: 1 },
          }),
        ),
      ).toEqual({ kind: 'not_found' });

      expect(
        await filingRefusal(
          filing.preview('p1', {
            connectionId: JIRA_ID,
            source: { manual_result_id: PASSED_MANUAL_ID },
          }),
        ),
      ).toEqual({ kind: 'not_failed' });

      await gateway.call((client) =>
        recordManualResult({
          client,
          path: { r: RUN_OPEN },
          body: { run_case_id: runCaseId(RUN_OPEN, 2), status: 'passed', note: 'Retest passed.' },
          headers: { 'Idempotency-Key': 'rec-1' },
        }),
      );
      expect(await filingRefusal(filing.preview('p1', jiraBody))).toEqual({ kind: 'superseded' });
    });

    it('refuses connection states and every forced preview error code', async () => {
      const { filing, toggles } = setup();
      expect((await filingRefusal(filing.preview('p1', jiraBody))).kind).toBe('write_disabled');

      toggles.setVariant('listTrackerConnections', 'jira-needs-reauth');
      expect((await filingRefusal(filing.preview('p1', jiraBody))).kind).toBe('reauth_required');

      toggles.setVariant('listTrackerConnections', 'jira-active,filing');
      expect(
        (await filingRefusal(filing.preview('p1', { connectionId: 'nope', source: manualSource })))
          .kind,
      ).toBe('not_found');
      expect(
        (
          await filingRefusal(
            filing.preview('p1', {
              connectionId: JIRA_ID,
              source: { manual_result_id: 'missing' },
            }),
          )
        ).kind,
      ).toBe('not_found');

      const expectations: [string, string][] = [
        ['not-failed', 'not_failed'],
        ['superseded', 'superseded'],
        ['content-refused', 'content_refused'],
        ['write-disabled', 'write_disabled'],
        ['reauth-required', 'reauth_required'],
        ['target-missing', 'target_missing'],
        ['provider-unavailable', 'provider_unavailable'],
        ['not-found', 'not_found'],
        ['forbidden', 'forbidden'],
        ['unauthorized', 'unauthorized'],
        ['payload-too-large', 'too_large'],
      ];
      for (const [variant, kind] of expectations) {
        toggles.setVariant('previewTrackerIssue', variant);
        expect((await filingRefusal(filing.preview('p1', jiraBody))).kind, variant).toBe(kind);
      }
      toggles.setVariant('previewTrackerIssue', 'rate-limited');
      expect(await filingRefusal(filing.preview('p1', jiraBody))).toEqual({
        kind: 'throttled',
        retryAfterSeconds: 3,
      });
      toggles.setVariant('previewTrackerIssue', 'throttled-30');
      expect(await filingRefusal(filing.preview('p1', jiraBody))).toEqual({
        kind: 'throttled',
        retryAfterSeconds: 30,
      });
      toggles.setVariant('previewTrackerIssue', 'unknown-code');
      expect((await filingRefusal(filing.preview('p1', jiraBody))).kind).toBe('other');
      toggles.setVariant('previewTrackerIssue', 'ok');
    });
  });
});
