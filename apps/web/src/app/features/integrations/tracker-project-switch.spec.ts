// Card state must not outlive its project or connect attempt; also the forbidden connect sentence,
// focus after a throttled retry, and the consent notice where writes are hidden.
import type { TrackerAuthorization } from '../../core/data/tracker-data.service';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import {
  pageClick,
  pageConnection,
  pageFailure,
  pageSetup,
} from './tracker-page-boundaries.testing';
import { deferred } from './tracker-work.testing';

provideLayoutTestStubs();

describe('TrackerIntegrationsPage on project switch and return', () => {
  it('closes the disconnect dialog for good when the project changes', async () => {
    const { harness, project, settle } = await pageSetup({
      lists: [[pageConnection('linear', 'active')], [], [pageConnection('linear', 'active')]],
    });

    await pageClick(await harness.within('linear', '[data-tracker-disconnect]'));
    expect(await harness.dialog()).not.toBeNull();

    project.set({ id: 'p2' });
    await settle();
    expect(await harness.dialog()).toBeNull();

    project.set({ id: 'p1' });
    await settle();
    expect(await harness.dialog()).toBeNull();
  });

  it('drops a connect refusal from the previous project after a switch back', async () => {
    const { harness, authorize, project, settle } = await pageSetup({
      lists: [[], [], []],
    });
    authorize.mockRejectedValueOnce(pageFailure('conflict', 'tracker_provider_unavailable'));

    await pageClick(await harness.within('jira_cloud', '[data-tracker-connect]'));
    expect(
      await harness.within('jira_cloud', '[data-tracker-failure="provider_unavailable"]'),
    ).not.toBeNull();

    project.set({ id: 'p2' });
    await settle();
    project.set({ id: 'p1' });
    await settle();

    expect(await harness.within('jira_cloud', '[data-tracker-failure]')).toBeNull();
  });

  it('aborts a pending connect when the page is destroyed and never navigates', async () => {
    const { router, harness, authorize, navigate } = await pageSetup();
    const pending = deferred<TrackerAuthorization>();
    authorize.mockReturnValueOnce(pending.promise);

    await pageClick(await harness.within('linear', '[data-tracker-connect]'));
    const signal = authorize.mock.calls[0]?.[2];
    expect(signal).toBeInstanceOf(AbortSignal);
    expect(signal?.aborted).toBe(false);

    router.fixture.destroy();
    expect(signal?.aborted).toBe(true);
    pending.resolve({ authorizationUrl: 'https://linear.app/a', expiresAt: '' });
    await Promise.resolve();
    await Promise.resolve();

    expect(navigate).not.toHaveBeenCalled();
  });

  it('aborts both pending connects when the page is destroyed and never navigates', async () => {
    const { router, harness, authorize, navigate } = await pageSetup();
    const first = deferred<TrackerAuthorization>();
    const second = deferred<TrackerAuthorization>();
    authorize.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);

    await pageClick(await harness.within('jira_cloud', '[data-tracker-connect]'));
    await pageClick(await harness.within('linear', '[data-tracker-connect]'));
    const signals = authorize.mock.calls.map((call) => call[2]);
    expect(signals[0]?.aborted).toBe(false);
    expect(signals[1]?.aborted).toBe(false);

    router.fixture.destroy();
    expect(signals[0]?.aborted).toBe(true);
    expect(signals[1]?.aborted).toBe(true);
    first.resolve({ authorizationUrl: 'https://auth.atlassian.com/a', expiresAt: '' });
    second.resolve({ authorizationUrl: 'https://linear.app/a', expiresAt: '' });
    await Promise.resolve();
    await Promise.resolve();

    expect(navigate).not.toHaveBeenCalled();
  });

  it('aborts a pending connect on a project switch and never navigates when the project returns', async () => {
    const { harness, authorize, navigate, project, settle } = await pageSetup();
    const pending = deferred<TrackerAuthorization>();
    authorize.mockReturnValueOnce(pending.promise);

    await pageClick(await harness.within('jira_cloud', '[data-tracker-connect]'));
    const signal = authorize.mock.calls[0]?.[2];
    expect(signal).toBeInstanceOf(AbortSignal);

    project.set({ id: 'p2' });
    await settle();
    expect(signal?.aborted).toBe(true);

    project.set({ id: 'p1' });
    await settle();
    pending.resolve({ authorizationUrl: 'https://auth.atlassian.com/a', expiresAt: '' });
    await settle();

    expect(navigate).not.toHaveBeenCalled();
  });

  it('ignores a disconnect throttled refusal that arrives after a project switch back', async () => {
    const connected = [pageConnection('linear', 'active')];
    const { harness, disconnect, project, settle } = await pageSetup({
      lists: [connected, [], connected],
    });
    let reject!: (reason: unknown) => void;
    const pending = new Promise<void>((_, fail) => {
      reject = fail;
    });
    disconnect.mockReturnValueOnce(pending);

    await pageClick(await harness.within('linear', '[data-tracker-disconnect]'));
    await pageClick(await harness.dialogConfirm());
    project.set({ id: 'p2' });
    await settle();
    project.set({ id: 'p1' });
    await settle();

    reject(pageFailure('rate_limited', 'rate_limited', 30));
    await settle();

    await pageClick(await harness.within('linear', '[data-tracker-disconnect]'));
    const confirm = await harness.dialogConfirm();
    expect(await confirm.getAttribute('aria-disabled')).toBe('false');
    expect(await harness.dialogError()).toBeNull();
  });

  it('ignores a disconnect answer from before a project switch back', async () => {
    const connected = [pageConnection('linear', 'active')];
    const { harness, disconnect, list, project, settle } = await pageSetup({
      lists: [connected, [], connected, [pageConnection('linear', 'disconnected')]],
    });
    const stale = deferred<void>();
    const fresh = deferred<void>();
    disconnect.mockReturnValueOnce(stale.promise).mockReturnValueOnce(fresh.promise);

    await pageClick(await harness.within('linear', '[data-tracker-disconnect]'));
    await pageClick(await harness.dialogConfirm());
    project.set({ id: 'p2' });
    await settle();
    project.set({ id: 'p1' });
    await settle();

    await pageClick(await harness.within('linear', '[data-tracker-disconnect]'));
    await pageClick(await harness.dialogConfirm());
    const listCalls = list.mock.calls.length;
    expect(await (await harness.dialogConfirm()).getAttribute('aria-disabled')).toBe('true');

    stale.resolve();
    await settle();
    expect(await (await harness.dialogConfirm()).getAttribute('aria-disabled')).toBe('true');
    expect(list.mock.calls.length).toBe(listCalls);

    fresh.resolve();
    await settle();
    expect(await harness.dialog()).toBeNull();
  });

  it('shows the import permission sentence when connect is forbidden', async () => {
    const { harness, authorize, settle } = await pageSetup();
    authorize.mockRejectedValueOnce(pageFailure('forbidden', 'forbidden'));

    await pageClick(await harness.within('jira_cloud', '[data-tracker-connect]'));
    await settle();

    expect(await harness.textOf('jira_cloud', '[data-tracker-failure="forbidden"]')).toContain(
      'You no longer have permission to change this project.',
    );
    expect(await (await harness.announcement()).text()).toBe(
      'You no longer have permission to change this project.',
    );
  });

  it('keeps focus on the Connect button when Retry replaces a throttled failure', async () => {
    const { router, harness, authorize, settle } = await pageSetup();
    authorize
      .mockRejectedValueOnce(pageFailure('rate_limited', 'rate_limited'))
      .mockResolvedValueOnce({ authorizationUrl: null, expiresAt: '' });

    await pageClick(await harness.within('linear', '[data-tracker-connect]'));
    await settle();

    const host = router.fixture.nativeElement as HTMLElement;
    const retry = host.querySelector<HTMLButtonElement>(
      '[data-tracker-card="linear"] [data-tracker-failure="throttled"] button',
    );
    const connect = host.querySelector<HTMLButtonElement>(
      '[data-tracker-card="linear"] [data-tracker-connect]',
    );
    expect(retry).not.toBeNull();
    expect(connect).not.toBeNull();
    retry?.focus();
    expect(document.activeElement).toBe(retry);

    retry?.click();
    await settle();

    expect(document.activeElement).toBe(connect);
    expect(document.activeElement).not.toBe(document.body);
  });

  it('omits the Open Import description for a narrow writer and adds it again on desktop', async () => {
    const { harness, desktop, settle } = await pageSetup({
      narrow: true,
      query: '?tracker=linear&consent=connected',
      lists: [[pageConnection('linear', 'active')]],
    });

    const notice = await harness.notice();
    expect(await notice?.text()).toContain('Linear is connected.');
    expect(await notice?.text()).not.toContain('Open Import');

    desktop.set(true);
    await settle();

    expect(await (await harness.notice())?.text()).toContain(
      'Open Import on the Linear card to choose what to bring in.',
    );
  });
});
