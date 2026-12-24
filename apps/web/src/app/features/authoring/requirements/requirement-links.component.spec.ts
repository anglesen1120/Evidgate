import { TestBed } from '@angular/core/testing';
import { REQUIREMENT_COVERAGE_COPY as results } from './requirement-coverage.copy';
import { REQUIREMENT_LINKS_COPY as copy } from './requirement-links.copy';
import {
  AddLinkDialogHarness,
  CaseDialogHarness,
  coverageStore,
  data,
  mount as mountPanel,
  response,
  TargetDialogHarness,
  UnlinkDialogHarness,
} from './requirement-link.testing';
import { fakeRoute, headOf, versionRow } from './requirements.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import type { HarnessLoader } from '@angular/cdk/testing';

provideLayoutTestStubs();

let rootLoader: HarnessLoader;

async function mount(store: ReturnType<typeof coverageStore>, removed = false) {
  const mounted = await mountPanel(store, removed);
  rootLoader = mounted.loader;
  return mounted.harness;
}

describe('RequirementLinksComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('AC3 keeps same-title cases distinct and shows the both-path automated id once', async () => {
    const harness = await mount(coverageStore(response));

    const text = await harness.text();
    expect(text).toContain('TC-1');
    expect(text).toContain('TC-2');
    expect(text.match(/auto-1/g)?.length).toBe(1);
  });

  it('AC4 shows unlinked, draft and approved states and each case result in words', async () => {
    const unlinked = await mount(
      coverageStore({
        ...response,
        targets: [],
        cases: [],
        link_count: 0,
        linked_case_count: 0,
        approved_case_count: 0,
      }),
    );
    expect(await unlinked.noLinks()).not.toBeNull();
    expect(await unlinked.noCases()).not.toBeNull();
    TestBed.resetTestingModule();

    const linked = await mount(coverageStore(response));
    const text = await linked.text();
    expect(text).toContain(copy.approvalDraft);
    expect(text).toContain(copy.approvalApproved);
    expect(await linked.caseResults()).toEqual([results.passed, results.notExecuted]);
  });

  it.each([
    ['failed', results.failed],
    ['blocked', results.blocked],
    ['skipped', results.skipped],
  ] as const)('names a %s latest result in the row and the case dialog', async (status, label) => {
    const [first] = response.cases;
    const harness = await mount(
      coverageStore({
        ...response,
        cases: [{ ...first!, latest_result: { ...first!.latest_result!, status } }],
      }),
    );

    expect(await harness.caseResults()).toEqual([label]);
    await harness.openCase();
    expect(await (await rootLoader.getHarness(CaseDialogHarness)).result()).toBe(label);
  });

  it('AC8 names read-only, stale-view and truncated states in words', async () => {
    const readOnlyRoute = fakeRoute();
    readOnlyRoute.canWrite.set(false);
    const readOnly = await mount(coverageStore(response, readOnlyRoute));
    expect(await readOnly.readOnlyNotice()).not.toBeNull();
    expect(await readOnly.addLink()).toBeNull();
    TestBed.resetTestingModule();

    const stale = coverageStore(response);
    stale.readStale.set(true);
    const staleHarness = await mount(stale);
    expect(await staleHarness.staleView()).not.toBeNull();
    TestBed.resetTestingModule();

    const truncated = await mount(coverageStore({ ...response, targets_truncated: true }));
    expect(await truncated.truncated()).not.toBeNull();
  });

  it('keeps View available to read-only users', async () => {
    const readOnlyRoute = fakeRoute();
    readOnlyRoute.canWrite.set(false);
    const harness = await mount(coverageStore(response, readOnlyRoute));

    expect(await harness.viewActions()).toHaveLength(2);
    expect(await harness.unlinkActions()).toHaveLength(0);
  });

  it('gives every row action its own name', async () => {
    const harness = await mount(
      coverageStore({
        ...response,
        targets: [
          response.targets[0]!,
          {
            ...response.targets[0]!,
            link_id: 'l3',
            version_no: 2,
            stale: false,
            state: 'current',
          },
        ],
      }),
    );

    const names = await harness.actionNames();
    expect(names).toHaveLength(6);
    expect(new Set(names).size).toBe(6);
  });

  it('confirms an unlink on a destructive button with Cancel focused first', async () => {
    const store = coverageStore(response);
    const harness = await mount(store);

    await harness.openUnlink();
    const dialog = await rootLoader.getHarness(UnlinkDialogHarness);
    expect(await (await dialog.cancel()).isFocused()).toBe(true);
    expect(await (await dialog.confirm()).getAttribute('class')).toContain('destructive');
    await (await dialog.cancel()).click();

    expect(store.unlink).not.toHaveBeenCalled();
  });

  it('announces a removed link and moves focus to the surviving heading', async () => {
    const store = coverageStore(response);
    const harness = await mount(store);

    await harness.openUnlink();
    await (await (await rootLoader.getHarness(UnlinkDialogHarness)).confirm()).click();

    expect(store.unlink).toHaveBeenCalledWith('l1');
    expect(await (await harness.linkStatus()).text()).toBe(copy.unlinkDone);
    await vi.waitFor(() => expect(document.activeElement?.id).toBe('requirement-links-title'));
  });

  it('announces an added link only after the dialog has closed', async () => {
    // jsdom runs no animations, so an exit animation is faked to hold the dialog in its closing state.
    let finishExit!: () => void;
    const exit = {
      playState: 'running' as const,
      finished: new Promise<void>((resolve) => (finishExit = resolve)),
    };
    Object.defineProperty(Element.prototype, 'getAnimations', {
      configurable: true,
      value(this: Element) {
        return this.getAttribute('data-state') === 'closed' ? [exit] : [];
      },
    });
    try {
      const store = coverageStore(response);
      const harness = await mount(store);
      const status = await harness.linkStatus();

      await (await harness.addLink())!.click();
      const dialog = await rootLoader.getHarness(AddLinkDialogHarness);
      await (await dialog.candidate()).click();
      await (await dialog.confirm()).click();

      expect(store.link).toHaveBeenCalledTimes(1);
      expect(document.querySelector('hlm-dialog-content')).not.toBeNull();
      expect(await status.text()).toBe('');

      finishExit();

      await vi.waitFor(async () => expect(await status.text()).toBe(copy.linkDone));
      expect(document.querySelector('hlm-dialog-content')).toBeNull();
      expect(await status.getAttribute('role')).toBe('status');
    } finally {
      Reflect.deleteProperty(Element.prototype, 'getAnimations');
    }
  });

  it('shows a refused unlink in the panel without announcing success', async () => {
    const store = coverageStore(response);
    store.unlink.mockImplementation(() => {
      store.unlinkFailure.set({ kind: 'not_found' });
      return Promise.resolve(false);
    });
    const harness = await mount(store);

    await harness.openUnlink();
    await (await (await rootLoader.getHarness(UnlinkDialogHarness)).confirm()).click();

    const alert = await harness.unlinkFailed();
    expect(await alert?.text()).toBe(copy.unlinkFailed);
    expect(await alert?.getAttribute('role')).toBe('alert');
    expect(await (await harness.linkStatus()).text()).toBe('');
  });

  it('refuses an unknown result shape instead of reporting no links', async () => {
    const store = coverageStore(undefined);
    store.refused.set(true);
    store.status.set('error');
    const harness = await mount(store);

    expect(await harness.unknown()).not.toBeNull();
    expect(await harness.noLinks()).toBeNull();
    expect(await harness.noCases()).toBeNull();
  });

  it('says there are no stale links when the filter empties the table', async () => {
    const store = coverageStore({
      ...response,
      stale_link_count: 0,
      targets: [response.targets[1]!],
    });
    store.setStaleOnly(true);
    const harness = await mount(store);

    expect(await harness.noStaleLinks()).not.toBeNull();
    expect(await harness.noLinks()).toBeNull();
  });

  it('offers neither Add link nor Unlink on a removed requirement', async () => {
    const harness = await mount(coverageStore(response), true);

    expect(await harness.addLink()).toBeNull();
    expect(await harness.unlinkActions()).toHaveLength(0);
    expect(await harness.removedNotice()).not.toBeNull();
  });

  it('offers relink and dismiss on a stale row only to a writer', async () => {
    const harness = await mount(coverageStore(response));
    const [relink] = await harness.relinkActions();
    expect(await relink!.getAttribute('aria-label')).toBe(
      copy.relinkNamed('Checklist item i1, pinned v1'),
    );
    expect(await harness.dismissActions()).toHaveLength(1);
    TestBed.resetTestingModule();

    const readOnlyRoute = fakeRoute();
    readOnlyRoute.canWrite.set(false);
    const readOnly = await mount(coverageStore(response, readOnlyRoute));
    expect(await readOnly.relinkActions()).toHaveLength(0);
    expect(await readOnly.dismissActions()).toHaveLength(0);
    TestBed.resetTestingModule();

    const removed = await mount(coverageStore(response), true);
    expect(await removed.relinkActions()).toHaveLength(0);
    expect(await removed.dismissActions()).toHaveLength(0);
  });

  it('shows a dismissed row as reviewed for the current version, still relinkable', async () => {
    const review = {
      reason: 'Only the wording <b>changed</b>.',
      reviewed_by_membership_id: null,
      reviewed_at: '2026-11-02T09:00:00Z',
    };
    const harness = await mount(
      coverageStore({
        ...response,
        reviewed_stale_link_count: 1,
        targets: [{ ...response.targets[0]!, review }],
      }),
    );

    const [reviewed] = await harness.reviewedRows();
    expect(await reviewed!.text()).toContain(copy.reviewedFor(2));
    expect(await reviewed!.text()).toContain('Only the wording <b>changed</b>.');
    expect(await harness.relinkActions()).toHaveLength(1);
    expect(await harness.dismissActions()).toHaveLength(0);
    expect(await (await harness.staleCounts())!.text()).toBe(copy.staleCounts(1, 1));
  });

  it('does not call a row current when its state contradicts its stale flag', async () => {
    const row = { ...response.targets[0]!, state: 'current' as const, stale: true };
    const harness = await mount(coverageStore({ ...response, targets: [row], cases: [] }));

    const pills = await Promise.all((await harness.statusPills()).map((pill) => pill.text()));
    expect(pills).toEqual([copy.needsReview]);
    expect(await harness.relinkActions()).toHaveLength(0);
  });

  it('asks for review of a state it does not know and never calls it current', async () => {
    const unknown = { ...response.targets[0]!, state: 'superseded' } as unknown;
    const store = coverageStore({
      ...response,
      targets: [unknown as (typeof response.targets)[number]],
      cases: [],
    });
    store.setStaleOnly(true);
    const harness = await mount(store);

    const pills = await Promise.all((await harness.statusPills()).map((pill) => pill.text()));
    expect(pills).toEqual([copy.needsReview]);
    expect(await harness.staleRows()).toHaveLength(0);
    expect(await harness.relinkActions()).toHaveLength(0);
    expect(await harness.dismissActions()).toHaveLength(0);
    expect(await harness.viewActions()).toHaveLength(1);
  });

  it('names both versions on a stale row and compares their text', async () => {
    data.listRequirementVersions.mockResolvedValue({
      items: [versionRow(2), versionRow(1, { body: 'Old <b>text</b>' })],
      next_cursor: null,
    });
    data.getRequirement.mockResolvedValue(headOf({ body: 'New text' }));
    const harness = await mount(coverageStore(response));

    const rows = await harness.staleRows();
    expect(rows).toHaveLength(1);
    expect(await rows[0]!.text()).toBe('Pinned v1 · Current v2 · Requirement changed');

    await (await harness.viewActions())[0]!.click();
    const dialog = await rootLoader.getHarness(TargetDialogHarness);
    const pinned = await dialog.pinned();
    expect(await pinned.text()).toBe('Old <b>text</b>');
    expect(await pinned.getAttribute('tabindex')).toBe('0');
    expect(await (await dialog.current()).text()).toBe('New text');
  });
});
