// Consent return classification: the callback carries no intent marker, so the connection list
// read after the return decides which variant the page announces.
import {
  connectionStateOf,
  consentNoticeStale,
  consentVariant,
  type ConsentOutcome,
} from './tracker-consent-return';
import type { TrackerConnectionDto, TrackerProviderId } from '../../core/data/tracker-data.service';

function connection(
  provider: TrackerProviderId,
  state: TrackerConnectionDto['state'],
  createIssue: boolean,
): TrackerConnectionDto {
  return {
    id: 'c-' + provider,
    provider,
    state,
    capabilities: { create_issue: createIssue },
    granted_scopes: [],
    created_at: '2026-12-01T00:00:00Z',
  };
}

describe('consent return classification', () => {
  const matrix: readonly [ConsentOutcome, boolean, boolean, string][] = [
    ['connected', true, true, 'write_enabled'],
    ['connected', true, false, 'connected'],
    ['connected', false, false, 'unconfirmed'],
    ['cancelled', true, false, 'write_unchanged'],
    ['cancelled', true, true, 'write_unchanged'],
    ['cancelled', false, false, 'cancelled'],
    ['failed', true, false, 'write_unchanged'],
    ['failed', false, false, 'failed'],
  ];

  it.each(matrix)(
    'outcome %s active=%s create_issue=%s answers %s',
    (outcome, active, createIssue, variant) => {
      expect(consentVariant(outcome, { active, createIssue })).toBe(variant);
    },
  );

  it('reads the provider connection state from the connection list', () => {
    const items = [connection('linear', 'active', true)];
    expect(connectionStateOf(items, 'linear')).toEqual({ active: true, createIssue: true });
    expect(connectionStateOf(items, 'jira_cloud')).toEqual({ active: false, createIssue: false });
    expect(connectionStateOf([connection('linear', 'needs_reauth', false)], 'linear')).toEqual({
      active: false,
      createIssue: false,
    });
  });

  it('marks a notice stale once the connection no longer supports what it announced', () => {
    expect(consentNoticeStale('connected', { active: false, createIssue: false })).toBe(true);
    expect(consentNoticeStale('connected', { active: true, createIssue: false })).toBe(false);
    expect(consentNoticeStale('write_enabled', { active: true, createIssue: false })).toBe(true);
    expect(consentNoticeStale('write_enabled', { active: true, createIssue: true })).toBe(false);
    expect(consentNoticeStale('write_unchanged', { active: false, createIssue: false })).toBe(true);
    expect(consentNoticeStale('cancelled', { active: false, createIssue: false })).toBe(false);
  });
});
