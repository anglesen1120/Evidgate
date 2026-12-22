import { manualChangeDetection } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import {
  TrackerDataService,
  type TrackerConnectionDto,
  type TrackerProviderId,
} from '../../core/data/tracker-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { TRACKER_NAVIGATE } from './tracker-connections.store';
import { TrackerIntegrationsPage } from './tracker-integrations.page';
import { PageHarness, WorkStubComponent } from './tracker-page.testing';
import { TrackerProviderCardComponent } from './tracker-provider-card.component';
import { TrackerWorkComponent } from './tracker-work.component';

provideLayoutTestStubs();

const IDS: Readonly<Record<TrackerProviderId, string>> = { jira_cloud: 'c-jira', linear: 'c-lin' };
const NAMES: Readonly<Record<TrackerProviderId, string>> = {
  jira_cloud: 'Jira Cloud',
  linear: 'Linear',
};

function connection(
  provider: TrackerProviderId,
  state: TrackerConnectionDto['state'],
  overrides: Partial<TrackerConnectionDto> = {},
): TrackerConnectionDto {
  return {
    id: IDS[provider],
    provider,
    state,
    capabilities: { create_issue: false },
    granted_scopes: ['read'],
    created_at: '2026-11-01T12:00:00Z',
    ...overrides,
  };
}

function failure(kind: ApiErrorKind, code: string, retryAfterSeconds: number | null = null) {
  return new ApiRequestError({
    kind,
    status: 0,
    code,
    message: 'Server says ' + code,
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds,
  });
}

interface Options {
  readonly lists?: readonly (readonly TrackerConnectionDto[] | Error)[];
  readonly permissions?: readonly string[];
  readonly narrow?: boolean;
  readonly query?: string;
}

async function setup(options: Options = {}) {
  const lists = options.lists ?? [[]];
  const list = vi.fn<TrackerDataService['listConnections']>();
  let calls = 0;
  list.mockImplementation(() => {
    const answer = lists[Math.min(calls++, lists.length - 1)] ?? [];
    return answer instanceof Error
      ? Promise.reject(answer)
      : Promise.resolve({ items: [...answer] });
  });
  const authorize = vi.fn<TrackerDataService['authorize']>();
  const disconnect = vi.fn<TrackerDataService['disconnect']>();
  const navigate = vi.fn<(url: string) => void>();
  const granted = new Set(options.permissions ?? ['project:read', 'project:write']);
  const desktop = signal(!options.narrow);
  const project = signal({ id: 'p1' });
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([{ path: 'trackers', component: TrackerIntegrationsPage }]),
      { provide: TrackerDataService, useValue: { listConnections: list, authorize, disconnect } },
      { provide: TRACKER_NAVIGATE, useValue: navigate },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.has(code),
          currentOrg: signal({ id: 'o1' }),
          currentProject: project,
          onSessionEnd: () => () => undefined,
        },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          canMutate: desktop,
          narrow: computed(() => !desktop()),
          allowsMutation: () => desktop(),
        },
      },
    ],
  });
  TestBed.overrideComponent(TrackerProviderCardComponent, {
    remove: { imports: [TrackerWorkComponent] },
    add: { imports: [WorkStubComponent] },
  });
  const router = await RouterTestingHarness.create('/trackers' + (options.query ?? ''));
  const harness = await TestbedHarnessEnvironment.loader(router.fixture).getHarness(PageHarness);
  const works = () =>
    router.fixture.debugElement
      .queryAll(By.directive(WorkStubComponent))
      .map((element) => element.componentInstance as WorkStubComponent);
  return { router, harness, list, authorize, disconnect, navigate, works, project };
}

const click = async (element: { click(): Promise<void> } | null): Promise<void> => {
  expect(element).not.toBeNull();
  await element?.click();
};

describe('TrackerIntegrationsPage card states', () => {
  const STATES = [
    { state: null, pill: 'Not connected', connect: 'Connect ', disconnect: false },
    { state: 'active', pill: 'Connected', connect: null, disconnect: true },
    { state: 'needs_reauth', pill: 'Reconnect needed', connect: 'Reconnect ', disconnect: true },
    { state: 'disconnected', pill: 'Disconnected', connect: 'Connect ', disconnect: false },
  ] as const;
  const CASES = (['jira_cloud', 'linear'] as const).flatMap((provider) =>
    STATES.map((expected) => ({ provider, ...expected })),
  );

  it.each(CASES)(
    'renders $provider as $pill',
    async ({ provider, state, pill, connect, disconnect }) => {
      const { harness, works } = await setup({
        lists: [state ? [connection(provider, state)] : []],
      });

      expect(await harness.textOf(provider, '[data-tracker-state]')).toBe(pill);
      const again = state === 'disconnected' ? ' again' : '';
      expect(await harness.textOf(provider, '[data-tracker-connect]')).toBe(
        connect ? connect + NAMES[provider] + again : null,
      );
      expect((await harness.within(provider, '[data-tracker-disconnect]')) !== null).toBe(
        disconnect,
      );
      const live = state === 'active' || state === 'needs_reauth';
      expect(works().map((work) => [work.provider(), work.connectionState()])).toEqual(
        live ? [[provider, state]] : [],
      );
    },
  );

  it('prefers the live connection over an older disconnected one', async () => {
    const { harness } = await setup({
      lists: [
        [
          connection('linear', 'disconnected', { id: 'old', created_at: '2026-12-01T00:00:00Z' }),
          connection('linear', 'active'),
        ],
      ],
    });

    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Connected');
  });

  it('shows a reader the status without any write control', async () => {
    const { harness, works } = await setup({
      permissions: ['project:read'],
      lists: [[connection('jira_cloud', 'needs_reauth')]],
    });

    expect(await harness.readOnly()).not.toBeNull();
    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Reconnect needed');
    expect(await harness.writeControls()).toHaveLength(0);
    expect(works().map((work) => work.canWrite())).toEqual([false]);
  });

  it('keeps status but no write control on a narrow screen', async () => {
    const { harness } = await setup({
      narrow: true,
      lists: [[connection('jira_cloud', 'active')]],
    });

    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Connected');
    expect(await harness.writeControls()).toHaveLength(0);
    expect(await harness.desktopNotice()).not.toBeNull();
  });
});

describe('TrackerIntegrationsPage read states', () => {
  it('refuses a member without project:read before asking the server', async () => {
    const { harness, list } = await setup({ permissions: [] });

    expect(await harness.forbidden()).not.toBeNull();
    expect(list).not.toHaveBeenCalled();
  });

  it('shows the forbidden pattern when the list is refused', async () => {
    const { harness } = await setup({ lists: [failure('forbidden', 'forbidden')] });

    expect(await harness.forbidden()).not.toBeNull();
    expect(await harness.cards()).toHaveLength(0);
  });

  it('offers a retry after a failed read and then shows both providers', async () => {
    const { harness } = await setup({ lists: [failure('unexpected', 'internal'), []] });

    expect(await harness.cards()).toHaveLength(0);
    await click(await harness.retry());

    expect(await harness.cards()).toHaveLength(2);
  });

  it('reads again on a stale connection, keeping the work section mounted', async () => {
    const { harness, works, list } = await setup({
      lists: [[connection('linear', 'active')], [connection('linear', 'needs_reauth')]],
    });
    const work = works()[0];

    work?.connectionStale.emit();

    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Reconnect needed');
    expect(list).toHaveBeenCalledTimes(2);
    expect(works()[0]).toBe(work);
  });

  it('shows loading, not the previous project cards, while the next project is read', async () => {
    const { router, harness, list, project } = await setup({
      lists: [[connection('linear', 'active')]],
    });
    list.mockReturnValue(new Promise(() => undefined));

    // The unanswered read never stabilizes, so change detection is driven by hand.
    await manualChangeDetection(async () => {
      project.set({ id: 'p2' });
      router.fixture.detectChanges();

      expect(await harness.loading()).not.toBeNull();
      expect(await harness.cards()).toHaveLength(0);
    });
  });
});

describe('TrackerIntegrationsPage consent return', () => {
  const RETURN = '?tracker=jira_cloud&consent=';

  it('confirms only a connection the list shows, announces it once and strips the query', async () => {
    const { harness } = await setup({
      query: RETURN + 'connected&fixture.variant.x=y',
      lists: [[connection('jira_cloud', 'active')]],
    });

    const notice = await harness.notice();
    expect(await notice?.text()).toContain('Jira Cloud is connected.');
    expect(await (await harness.announcement()).text()).toBe('Jira Cloud is connected.');
    expect(TestBed.inject(Router).url).toBe('/trackers?fixture.variant.x=y');
  });

  it.each([
    { name: 'no connection', items: [] },
    { name: 'a connection needing reauthorisation', items: ['needs_reauth'] as const },
  ])('never shows a forged success as connected with $name', async ({ items }) => {
    const { harness } = await setup({
      query: RETURN + 'connected',
      lists: [items.map((state) => connection('jira_cloud', state))],
    });

    expect(await (await harness.notice())?.text()).toContain(
      'We could not confirm the Jira Cloud connection.',
    );
    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).not.toBe('Connected');
  });

  it.each([
    { consent: 'cancelled', text: 'Jira Cloud connection cancelled.' },
    { consent: 'failed', text: 'The Jira Cloud connection was not completed.' },
  ])('reports a $consent consent and stays not connected', async ({ consent, text }) => {
    const { harness } = await setup({ query: RETURN + consent });

    expect(await (await harness.notice())?.text()).toContain(text);
    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Not connected');
  });

  it.each(['?tracker=jira_cloud&consent=yes', '?tracker=github&consent=connected'])(
    'ignores %s and strips it',
    async (query) => {
      const { harness } = await setup({
        query,
        lists: [[connection('jira_cloud', 'active')]],
      });

      expect(await harness.notice()).toBeNull();
      expect(TestBed.inject(Router).url).toBe('/trackers');
    },
  );
});

describe('TrackerIntegrationsPage connect', () => {
  it('leaves for the consent screen once, showing the busy label', async () => {
    const { harness, authorize, navigate } = await setup();
    authorize.mockResolvedValue({
      authorizationUrl: 'https://auth.atlassian.com/a',
      expiresAt: '',
    });

    await click(await harness.within('jira_cloud', '[data-tracker-connect]'));
    await click(await harness.within('jira_cloud', '[data-tracker-connect]'));

    expect(authorize.mock.calls.map((call) => call.slice(0, 2))).toEqual([['p1', 'jira_cloud']]);
    expect(navigate).toHaveBeenCalledExactlyOnceWith('https://auth.atlassian.com/a');
    expect(await harness.textOf('jira_cloud', '[data-tracker-connect]')).toBe(
      'Opening Jira Cloud…',
    );
  });

  it('frees the button when the browser restores the page', async () => {
    const { harness, authorize } = await setup();
    authorize.mockResolvedValue({ authorizationUrl: 'https://linear.app/a', expiresAt: '' });
    await click(await harness.within('linear', '[data-tracker-connect]'));

    window.dispatchEvent(Object.assign(new Event('pageshow'), { persisted: true }));

    expect(await harness.textOf('linear', '[data-tracker-connect]')).toBe('Connect Linear');
  });

  it('does not follow a consent address the client refused', async () => {
    const { harness, authorize, navigate } = await setup();
    authorize.mockResolvedValue({ authorizationUrl: null, expiresAt: '' });

    await click(await harness.within('linear', '[data-tracker-connect]'));

    expect(navigate).not.toHaveBeenCalled();
    expect(await harness.textOf('linear', '[data-tracker-failure="failed"]')).toContain(
      'Could not open Linear. Try again.',
    );
  });

  it.each([
    {
      code: 'tracker_provider_unavailable',
      shown: 'provider_unavailable',
      text: 'Jira Cloud is not set up on this Evidgate installation. Ask your administrator.',
    },
    { code: 'other_conflict', shown: 'failed', text: 'Could not open Jira Cloud. Try again.' },
  ])('explains a $code refusal on the card', async ({ code, shown, text }) => {
    const { harness, authorize } = await setup();
    authorize.mockRejectedValue(failure('conflict', code));

    await click(await harness.within('jira_cloud', '[data-tracker-connect]'));

    expect(await harness.textOf('jira_cloud', `[data-tracker-failure="${shown}"]`)).toContain(text);
    expect(await (await harness.announcement()).text()).toBe(text);
  });

  it('reads the list again when the connection already exists', async () => {
    const { harness, authorize } = await setup({
      lists: [[], [connection('jira_cloud', 'active')]],
    });
    authorize.mockRejectedValue(failure('conflict', 'tracker_connection_exists'));

    await click(await harness.within('jira_cloud', '[data-tracker-connect]'));

    expect(await harness.textOf('jira_cloud', '[data-tracker-state]')).toBe('Connected');
    expect(
      await harness.textOf('jira_cloud', '[data-tracker-failure="connection_exists"]'),
    ).toContain('Jira Cloud is already connected.');
  });

  it('waits out a throttle before connect can be tried again', async () => {
    const { harness, authorize } = await setup();
    authorize.mockRejectedValue(failure('rate_limited', 'rate_limited', 30));

    await click(await harness.within('linear', '[data-tracker-connect]'));
    await click(await harness.within('linear', '[data-tracker-connect]'));

    expect(authorize).toHaveBeenCalledTimes(1);
    expect(await harness.within('linear', '[data-tracker-failure="throttled"]')).not.toBeNull();
  });
});

describe('TrackerIntegrationsPage disconnect', () => {
  const connected = [connection('linear', 'active')];
  const gone = [connection('linear', 'disconnected')];

  it('changes nothing on cancel and returns focus to the button', async () => {
    const { harness, disconnect } = await setup({ lists: [connected] });
    const opener = await harness.within('linear', '[data-tracker-disconnect]');
    await opener?.focus();
    await click(opener);

    expect(await (await harness.dialog())?.text()).toContain('Imported requirements stay.');
    await (await harness.dialogCancel()).click();

    expect(await harness.dialog()).toBeNull();
    expect(disconnect).not.toHaveBeenCalled();
    expect(await opener?.isFocused()).toBe(true);
  });

  it('disconnects, reads again, announces it and focuses the card', async () => {
    const { harness, disconnect } = await setup({ lists: [connected, gone] });
    disconnect.mockResolvedValue(undefined);

    await click(await harness.within('linear', '[data-tracker-disconnect]'));
    await (await harness.dialogConfirm()).click();

    expect(disconnect.mock.calls.map((call) => call.slice(0, 2))).toEqual([['p1', 'c-lin']]);
    expect(await harness.dialog()).toBeNull();
    expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Disconnected');
    expect(await (await harness.announcement()).text()).toBe('Linear disconnected');
    expect(document.activeElement?.getAttribute('data-tracker-card')).toBe('linear');
  });

  it('moves focus to the Disconnect button when a throttled disconnect retries', async () => {
    const { harness, disconnect } = await setup({ lists: [connected, gone] });
    disconnect
      .mockRejectedValueOnce(failure('rate_limited', 'rate_limited'))
      .mockReturnValueOnce(new Promise<void>(() => undefined));

    await click(await harness.within('linear', '[data-tracker-disconnect]'));
    await click(await harness.dialogConfirm());
    const retry = document.querySelector<HTMLButtonElement>(
      '[data-tracker-dialog] app-retry-after button',
    );
    expect(retry).not.toBeNull();
    retry?.focus();
    expect(document.activeElement).toBe(retry);

    retry?.click();
    const confirm = await harness.dialogConfirm();
    expect(await confirm.isFocused()).toBe(true);
    expect(document.activeElement).not.toBe(document.body);
  });

  it('keeps the dialog after a failure and retries with the same idempotency key', async () => {
    const { harness, disconnect } = await setup({ lists: [connected, gone] });
    disconnect
      .mockRejectedValueOnce(failure('unexpected', 'internal'))
      .mockResolvedValue(undefined);

    await click(await harness.within('linear', '[data-tracker-disconnect]'));
    await (await harness.dialogConfirm()).click();
    expect(await (await harness.dialogError())?.text()).toContain('Could not disconnect Linear.');
    await (await harness.dialogConfirm()).click();

    const keys = disconnect.mock.calls.map((call) => call[2]);
    expect(keys).toHaveLength(2);
    expect(keys[1]).toBe(keys[0]);
    expect(await harness.dialog()).toBeNull();
  });

  it.each(['not_found', 'conflict'] as const)(
    'closes and reads again when the connection answers %s',
    async (kind) => {
      const { harness, disconnect, list } = await setup({ lists: [connected, gone] });
      disconnect.mockRejectedValue(failure(kind, kind));

      await click(await harness.within('linear', '[data-tracker-disconnect]'));
      await (await harness.dialogConfirm()).click();

      expect(await harness.dialog()).toBeNull();
      expect(list).toHaveBeenCalledTimes(2);
      expect(await harness.textOf('linear', '[data-tracker-state]')).toBe('Disconnected');
    },
  );
});
