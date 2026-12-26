import { TestBed, type ComponentFixture } from '@angular/core/testing';

import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RoleProfilesPage } from './role-profiles.page';
import {
  OFFERED_SEEDS,
  refusal,
  SEEDS,
  setupRoleProfiles,
  SUMMARIES,
  type RoleProfilesSetup,
} from './role-profiles.page.testing';
import { RoleProfilesPageHarness } from './role-profiles.testing';

provideLayoutTestStubs();

describe('RoleProfilesPage', () => {
  let setup: RoleProfilesSetup;
  let harness: RoleProfilesPageHarness;
  let fixture: ComponentFixture<RoleProfilesPage>;

  beforeEach(() => {
    setup = setupRoleProfiles();
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount(): Promise<void> {
    ({ fixture, harness } = await setup.mount(RoleProfilesPage, RoleProfilesPageHarness));
  }

  const clone = () => harness.click('[data-role-seed-clone]');

  it('lists custom profiles with retired ones marked, and the read-only seeds', async () => {
    await mount();

    for (const row of SUMMARIES) {
      expect(await harness.textOf(`[data-role-profile="${row.id}"]`)).toContain(row.name);
    }
    expect(await harness.count('[data-role-retired="true"]')).toBe(1);
    expect(await harness.count('[data-role-seed]')).toBe(OFFERED_SEEDS.length);
    expect(await harness.count('[data-role-seeds] input, [data-role-seeds] textarea')).toBe(0);
  });

  it('hides the run-result templates until their screens open', async () => {
    await mount();

    expect(await harness.count('[data-role-seed-kind="release_summary"]')).toBe(0);
    expect(await harness.count('[data-role-seed-kind="failure_triage"]')).toBe(0);
    expect(await harness.count('[data-role-seed-kind="checklist"]')).toBeGreaterThan(0);
  });

  it.each([
    ['releases', 'release_summary', 'Release summary', 'failure_triage'],
    ['runs', 'failure_triage', 'Failure triage', 'release_summary'],
  ])('offers the %s templates once that entry is open', async (entry, kind, name, other) => {
    TestBed.resetTestingModule();
    setup = setupRoleProfiles({ openEntries: [entry] });

    await mount();

    expect(await harness.textOf(`[data-role-seed-kind="${kind}"]`)).toContain(name);
    expect(await harness.count(`[data-role-seed-kind="${other}"]`)).toBe(0);
    expect(await harness.count('[data-role-seed]')).toBe(OFFERED_SEEDS.length + 1);
  });

  it('names the stored kinds of a profile whose kinds are not offered yet', async () => {
    setup.data.list.mockResolvedValue({
      items: [{ ...SUMMARIES[0], allowed_output_kinds: ['failure_triage', 'release_summary'] }],
      next_cursor: null,
    });

    await mount();

    const list = await harness.textOf('[data-role-list]');
    expect(list).toContain('Failure triage, Release summary');
    expect(list).not.toContain('_');
  });

  it('clones a seed into a new profile and opens it', async () => {
    await mount();

    await clone();

    expect(setup.data.create).toHaveBeenCalledWith(
      'p1',
      { clone_seed: { id: SEEDS[0]?.id, seed_version: SEEDS[0]?.seed_version } },
      expect.any(String),
    );
    expect(setup.navigate).toHaveBeenCalledWith(
      ['/orgs', 'o1', 'projects', 'p1', 'ai-settings', 'role-profiles', 'created-profile'],
      { state: { created: true } },
    );
  });

  it('reuses the key when a clone answer is lost', async () => {
    setup.data.create.mockRejectedValueOnce(refusal('network', { retryable: true }));
    await mount();

    await clone();
    expect(await harness.count('[data-role-clone-error]')).toBe(1);
    await clone();

    const [first, second] = setup.data.create.mock.calls;
    expect(second?.[2]).toBe(first?.[2]);
  });

  it('says why a clone past the limit was refused', async () => {
    setup.data.create.mockRejectedValue(
      refusal('validation', {
        status: 422,
        details: [{ path: '/clone_seed', reason: 'profile_quota_exceeded' }],
      }),
    );
    await mount();

    await clone();

    expect(await harness.textOf('[data-role-clone-error]')).toContain('Profile limit reached');
    expect(await harness.textOf('[data-role-clone-error] [role="alert"]')).toContain(
      `Could not clone ${SEEDS[0]?.profile_defaults.name}`,
    );
    expect(setup.navigate).not.toHaveBeenCalled();
  });

  it('keeps everything readable and disables writing without project:write', async () => {
    setup.writable.set(false);

    await mount();

    expect(await harness.count('[data-role-profile]')).toBe(SUMMARIES.length);
    expect(await harness.disabled('[data-role-new]')).toBe(true);
    expect(await harness.disabled('[data-role-seed-clone]')).toBe(true);
    expect(await harness.attribute('[data-role-seed-clone]', 'aria-describedby')).toBe(
      'role-profiles-denied',
    );
    expect(await harness.textOf('[data-role-denied]')).toContain('project:write');
  });

  it('offers no write on a narrow screen', async () => {
    setup.narrow.set(true);

    await mount();

    expect(await harness.count('[data-role-new]')).toBe(0);
    expect(await harness.count('[data-role-seed-clone]')).toBe(0);
    expect(await harness.count('[data-role-seed]')).toBe(OFFERED_SEEDS.length);
  });

  it('shows the empty states of both lists', async () => {
    setup.data.list.mockResolvedValue({ items: [], next_cursor: null });
    setup.data.seeds.mockResolvedValue({ items: [], complete: true });

    await mount();

    expect(await harness.textOf('[data-role-list]')).toContain('No custom profiles yet');
    expect(await harness.count('[data-role-seeds-empty]')).toBe(1);
  });

  it.each([
    ['unavailable', 503],
    ['forbidden', 403],
    ['not_found', 404],
  ] as const)('shows the %s state instead of rows', async (kind, status) => {
    setup.data.list.mockRejectedValue(refusal(kind, { status }));

    await mount();

    expect(await harness.count('[data-role-list] app-request-state')).toBeGreaterThan(0);
    expect(await harness.count('[data-role-profile]')).toBe(0);
    expect(await harness.count('[data-role-list] app-empty-pattern')).toBe(0);
  });

  it('walks to the next page with the served cursor', async () => {
    setup.data.list.mockResolvedValueOnce({ items: SUMMARIES, next_cursor: 'page-2' });
    await mount();

    await harness.click('[data-role-list] button[data-page="next"]');

    expect(setup.data.list).toHaveBeenLastCalledWith('p1', 'page-2', expect.anything(), 20);
  });

  it.each([
    ['is pending', () => new Promise<never>(() => undefined)],
    ['has failed', () => Promise.reject(refusal('unavailable', { status: 503 }))],
  ])('reports no repeated cursor while the next page %s', async (_, answer) => {
    setup.data.list.mockResolvedValueOnce({ items: SUMMARIES, next_cursor: 'page-2' });
    await mount();
    setup.data.list.mockImplementationOnce(answer);

    // The harness waits for stability, which a page that never answers would withhold.
    const screen = fixture.nativeElement as HTMLElement;
    screen.querySelector<HTMLButtonElement>('[data-role-list] button[data-page="next"]')?.click();
    await new Promise((resolve) => setTimeout(resolve));
    TestBed.tick();

    expect(setup.data.list).toHaveBeenLastCalledWith('p1', 'page-2', expect.anything(), 20);
    expect(screen.textContent).not.toContain('repeated a page cursor');
  });

  it('stops the walk when the server repeats a cursor', async () => {
    setup.data.list.mockResolvedValue({ items: SUMMARIES, next_cursor: 'page-2' });
    await mount();

    await harness.click('[data-role-list] button[data-page="next"]');

    expect(await harness.text()).toContain('repeated a page cursor');
  });
});
