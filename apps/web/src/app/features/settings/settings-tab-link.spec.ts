import { settingsTabLink } from './settings-tab-link';

const all = () => true;

describe('settingsTabLink', () => {
  it('routes to a tab the caller can open in this build', () => {
    expect(settingsTabLink('org1', 'audit', all)).toEqual(['/orgs', 'org1', 'settings', 'audit']);
    expect(settingsTabLink('org1', 'security-events', all, () => true)).toEqual([
      '/orgs',
      'org1',
      'settings',
      'security-events',
    ]);
  });

  it('gives no route without the permission, the phase or an organization', () => {
    expect(settingsTabLink('org1', 'audit', () => false)).toBeNull();
    expect(settingsTabLink('org1', 'security-events', all, () => false)).toBeNull();
    expect(settingsTabLink('org1', 'support-access', all, () => false)).toBeNull();
    expect(settingsTabLink(undefined, 'audit', all)).toBeNull();
  });
});
