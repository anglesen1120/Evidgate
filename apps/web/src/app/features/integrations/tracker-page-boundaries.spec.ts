// Boundaries of the project Integrations page: forged or repeated consent queries, a project switch
// while a write is in flight, and a doubled disconnect confirmation.
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';

import type { TrackerAuthorization } from '../../core/data/tracker-data.service';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { pageClick, pageConnection, pageSetup } from './tracker-page-boundaries.testing';
import { deferred } from './tracker-work.testing';

provideLayoutTestStubs();

describe('TrackerIntegrationsPage boundaries', () => {
  it('does not confirm Jira Cloud from a return while only Linear is connected', async () => {
    const { harness } = await pageSetup({
      query: '?tracker=jira_cloud&consent=connected',
      lists: [[pageConnection('linear', 'active')]],
    });

    const notice = await harness.notice();
    expect(await notice?.text()).toContain('We could not confirm the Jira Cloud connection.');
    expect(await notice?.text()).not.toContain('Jira Cloud is connected.');
    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Not connected');
    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Connected');
    expect(TestBed.inject(Router).url).toBe('/trackers');
  });

  it('keeps the first repeated consent value and ignores a later connected value', async () => {
    const { harness } = await pageSetup({
      query: '?tracker=jira_cloud&consent=cancelled&consent=connected',
      lists: [[pageConnection('jira_cloud', 'active')]],
    });

    // Cancelled on an active connection is a write consent; the later `connected` is ignored.
    expect(await (await harness.notice())?.text()).toContain('Jira Cloud: nothing was changed.');
    expect(await (await harness.notice())?.text()).not.toContain('Jira Cloud is connected.');
    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Connected');
    expect(TestBed.inject(Router).url).toBe('/trackers');
  });

  it('keeps the first repeated tracker value and strips both query keys', async () => {
    const { harness } = await pageSetup({
      query: '?tracker=github&tracker=jira_cloud&consent=connected&keep=1',
      lists: [[pageConnection('jira_cloud', 'active')]],
    });

    expect(await harness.notice()).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/trackers?keep=1');
  });

  it('does not confirm connected for a disconnected connection', async () => {
    const { harness, works } = await pageSetup({
      query: '?tracker=linear&consent=connected',
      lists: [[pageConnection('linear', 'disconnected')]],
    });

    expect(await (await harness.notice())?.text()).toContain(
      'We could not confirm the Linear connection.',
    );
    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Disconnected');
    expect(works()).toHaveLength(0);
  });

  it('ignores an unknown consent outcome and strips only the consent keys', async () => {
    const { harness } = await pageSetup({
      query: '?tracker=linear&consent=approved&keep=1',
      lists: [[pageConnection('linear', 'disconnected')]],
    });

    expect(await harness.notice()).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/trackers?keep=1');
  });

  it('drops a connected notice once the connection needs reauthorisation', async () => {
    const { harness, works, settle } = await pageSetup({
      query: '?tracker=jira_cloud&consent=connected',
      lists: [
        [pageConnection('jira_cloud', 'active')],
        [pageConnection('jira_cloud', 'needs_reauth')],
      ],
    });
    expect(await harness.notice()).not.toBeNull();

    works()[0]?.connectionStale.emit();
    await settle();

    expect(await harness.notice()).toBeNull();
    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Reconnect needed');
  });

  it('ignores a pending connect answer after the project changed', async () => {
    const { harness, authorize, navigate, project, settle } = await pageSetup();
    const pending = deferred<TrackerAuthorization>();
    authorize.mockReturnValueOnce(pending.promise);

    await pageClick(await harness.within('jira_cloud', '[data-tracker-connect]'));
    expect(await harness.textOf('jira_cloud', '[data-tracker-connect]')).toBe(
      'Opening Jira Cloud…',
    );

    project.set({ id: 'p2' });
    await settle();
    pending.resolve({ authorizationUrl: 'https://auth.atlassian.com/a', expiresAt: '' });
    await settle();

    expect(navigate).not.toHaveBeenCalled();
    expect(await harness.textOf('jira_cloud', '[data-tracker-connect]')).toBe('Connect Jira Cloud');
    expect(await harness.within('jira_cloud', '[data-tracker-failure]')).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/trackers');
  });

  it('reads the next project when a connect was refused while switching', async () => {
    const { harness, authorize, navigate, project, list, settle } = await pageSetup({
      lists: [[], [pageConnection('linear', 'active')]],
    });
    const pending = deferred<TrackerAuthorization>();
    authorize.mockReturnValueOnce(pending.promise);

    await pageClick(await harness.within('jira_cloud', '[data-tracker-connect]'));
    project.set({ id: 'p2' });
    await settle();
    pending.resolve({ authorizationUrl: null, expiresAt: '' });
    await settle();

    expect(navigate).not.toHaveBeenCalled();
    expect(list).toHaveBeenCalledTimes(2);
    expect(await harness.within('jira_cloud', '[data-tracker-failure]')).toBeNull();
    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Connected');
  });

  it('disconnects once when the confirmation button is clicked twice', async () => {
    const { harness, disconnect, settle } = await pageSetup({
      lists: [[pageConnection('linear', 'active')], [pageConnection('linear', 'disconnected')]],
    });
    const pending = deferred<void>();
    disconnect.mockReturnValueOnce(pending.promise);

    await pageClick(await harness.within('linear', '[data-tracker-disconnect]'));
    const confirm = await harness.dialogConfirm();
    const first = confirm.click();
    const second = confirm.click();
    await settle();
    expect(disconnect).toHaveBeenCalledTimes(1);

    pending.resolve(undefined);
    await first;
    await second;
    await settle();

    expect(await harness.dialog()).toBeNull();
    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Disconnected');
    expect(document.activeElement?.getAttribute('data-tracker-card')).toBe('linear');
  });
});
