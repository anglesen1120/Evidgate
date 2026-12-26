import { TestBed } from '@angular/core/testing';
import type { RoleProfile } from '@evidgate/sdk';

import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RoleProfileEditorPage } from './role-profile-editor.page';
import { HEAD, setupRoleProfiles, type RoleProfilesSetup } from './role-profiles.page.testing';
import { RoleProfileEditorHarness } from './role-profiles.testing';

provideLayoutTestStubs();

const box = (kind: string) => `#role-kind-${kind}`;
const STORED: RoleProfile = {
  ...HEAD,
  content: { ...HEAD.content, allowed_output_kinds: ['checklist', 'release_summary'] },
};

describe('RoleProfileEditorPage run-result output kinds', () => {
  let setup: RoleProfilesSetup;
  let harness: RoleProfileEditorHarness;

  afterEach(() => TestBed.resetTestingModule());

  async function open(openEntries: readonly string[], profile = HEAD): Promise<void> {
    setup = setupRoleProfiles({ profileId: HEAD.id, openEntries });
    setup.data.read.mockResolvedValue(profile);
    ({ harness } = await setup.mount(RoleProfileEditorPage, RoleProfileEditorHarness));
  }

  it('does not list them for a profile that does not allow them', async () => {
    await open([]);

    expect(await harness.count(box('checklist'))).toBe(1);
    expect(await harness.count(box('release_summary'))).toBe(0);
    expect(await harness.count(box('failure_triage'))).toBe(0);
  });

  it('lets them be chosen once their entries are open', async () => {
    await open(['releases', 'runs']);

    expect(await harness.textOf('#role-kind-label-release_summary')).toBe('Release summary');
    await harness.click(box('failure_triage'));
    await harness.submit();

    const body: unknown = setup.data.save.mock.calls[0]?.[2];
    expect(body).toMatchObject({
      content: { allowed_output_kinds: expect.arrayContaining(['failure_triage']) as unknown },
    });
    expect(await harness.count('[data-role-kind-closed]')).toBe(0);
  });

  it('keeps one the profile already allows locked, named and saved', async () => {
    await open([], STORED);

    const label = await harness.textOf('#role-kind-label-release_summary');
    expect(label).toContain('Release summary');
    expect(label).toContain('not available yet');
    expect(await harness.disabled(box('release_summary'))).toBe(true);
    expect(await harness.attribute(box('release_summary'), 'aria-checked')).toBe('true');
    expect(await harness.count(box('failure_triage'))).toBe(0);

    await harness.click(box('checklist'));
    await harness.fill('role-name', 'Renamed');
    await harness.submit();

    const body: unknown = setup.data.save.mock.calls[0]?.[2];
    expect(body).toMatchObject({ content: { allowed_output_kinds: ['release_summary'] } });
  });
});
