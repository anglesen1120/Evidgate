// The "Filing bugs" block and the withdraw dialog through the integrations page: what is on screen
// without the right or on a narrow one, what a press sends, what each consent return says and where
// focus goes.
import { TestKey } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import {
  TrackerDataService,
  type TrackerConnectionDto,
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

function jira(
  createIssue: boolean,
  state: TrackerConnectionDto['state'] = 'active',
): TrackerConnectionDto {
  return {
    id: 'c-jira',
    provider: 'jira_cloud',
    state,
    capabilities: { create_issue: createIssue },
    granted_scopes: ['read'],
    created_at: '2026-11-01T12:00:00Z',
  };
}

function refused(kind: ApiErrorKind, status: number, code: string) {
  return new ApiRequestError({
    kind,
    status,
    code,
    message: 'Server says ' + code,
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
  });
}

interface Options {
  readonly lists?: readonly (readonly TrackerConnectionDto[])[];
  readonly permissions?: readonly string[];
  readonly narrow?: boolean;
  readonly query?: string;
}

async function setup(options: Options = {}) {
  const lists = options.lists ?? [[jira(false)]];
  let calls = 0;
  const list = vi.fn<TrackerDataService['listConnections']>(() =>
    Promise.resolve({ items: [...(lists[Math.min(calls++, lists.length - 1)] ?? [])] }),
  );
  const authorizeWrite = vi.fn<TrackerDataService['authorizeWrite']>();
  const withdrawWrite = vi.fn<TrackerDataService['withdrawWrite']>();
  const navigate = vi.fn<(url: string) => void>();
  const granted = new Set(options.permissions ?? ['project:read', 'project:write']);
  const desktop = signal(!options.narrow);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([{ path: 'trackers', component: TrackerIntegrationsPage }]),
      {
        provide: TrackerDataService,
        useValue: { listConnections: list, authorizeWrite, withdrawWrite },
      },
      { provide: TRACKER_NAVIGATE, useValue: navigate },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.has(code),
          currentOrg: signal({ id: 'o1' }),
          currentProject: signal({ id: 'p1' }),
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
  const card = (selector: string) => harness.within('jira_cloud', selector);
  const text = (selector: string) => harness.textOf('jira_cloud', selector);
  const root = router.fixture.nativeElement as HTMLElement;
  const announced = () => root.querySelector('[data-tracker-write-announcement]')?.textContent;
  return { harness, list, authorizeWrite, withdrawWrite, navigate, desktop, card, text, announced };
}

const press = async (element: { click(): Promise<void> } | null): Promise<void> => {
  expect(element).not.toBeNull();
  await element?.click();
};

describe('tracker card: who gets the controls', () => {
  it('has no block for a connection that must be authorised again', async () => {
    const { card } = await setup({ lists: [[jira(false, 'needs_reauth')]] });

    expect(await card('app-tracker-write-block')).toBeNull();
  });

  it.each([
    { name: 'without project:write', options: { permissions: ['project:read'] } },
    { name: 'on a narrow screen', options: { narrow: true } },
  ])('shows the status and what is sent, and no button, $name', async ({ options }) => {
    for (const createIssue of [false, true]) {
      TestBed.resetTestingModule();
      const { card, text, authorizeWrite, withdrawWrite } = await setup({
        ...options,
        lists: [[jira(createIssue)]],
      });

      expect(await text('[data-tracker-write-state]')).toContain(
        createIssue ? 'Allowed.' : 'Evidgate does not create anything in Jira Cloud.',
      );
      expect(await text('[data-tracker-disclosure]')).toContain('No files, user names or logs.');
      expect(await card('app-tracker-write-block button')).toBeNull();
      expect(authorizeWrite).not.toHaveBeenCalled();
      expect(withdrawWrite).not.toHaveBeenCalled();
    }
  });
});

describe('tracker card: allow issue creation', () => {
  it('describes the button with what is sent and leaves for the consent screen once', async () => {
    const { card, text, authorizeWrite, navigate } = await setup();
    authorizeWrite.mockResolvedValue({
      authorizationUrl: 'https://auth.atlassian.com/authorize',
      expiresAt: '',
    });
    const button = await card('[data-tracker-allow]');
    const disclosure = await card('[data-tracker-disclosure]');
    expect(await button?.getAttribute('aria-describedby')).toBe(
      await disclosure?.getAttribute('id'),
    );

    await press(button);
    await press(button);

    expect(authorizeWrite).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenCalledWith('https://auth.atlassian.com/authorize');
    expect(await text('[data-tracker-allow]')).toBe('Opening Jira Cloud…');
    expect(await button?.getAttribute('aria-busy')).toBe('true');
  });

  it.each([
    {
      name: 'a foreign consent address',
      answer: null,
      says: 'Could not open Jira Cloud. Try again.',
      reads: 1,
    },
    {
      name: 'a grant that must be renewed',
      answer: refused('conflict', 409, 'tracker_reauth_required'),
      says: 'Reconnect Jira Cloud before allowing issue creation.',
      reads: 2,
    },
    {
      name: 'a server fault',
      answer: refused('unexpected', 500, 'internal'),
      says: 'Could not open Jira Cloud. Try again.',
      reads: 1,
    },
    {
      name: 'a code without words',
      answer: refused('conflict', 409, 'tracker_something_new'),
      says: 'Could not open Jira Cloud. Request id: req-1',
      reads: 1,
    },
  ])('shows and announces $name, and stays', async ({ answer, says, reads }) => {
    const { card, text, authorizeWrite, navigate, list, announced } = await setup();
    if (answer) authorizeWrite.mockRejectedValue(answer);
    else authorizeWrite.mockResolvedValue({ authorizationUrl: null, expiresAt: '' });

    await press(await card('[data-tracker-allow]'));

    expect(await text('[data-tracker-write-failure]')).toContain(says);
    expect(announced()).toContain(says);
    expect(navigate).not.toHaveBeenCalled();
    expect(list).toHaveBeenCalledTimes(reads);
  });
});

describe('tracker card: coming back from the consent screen', () => {
  // A narrower grant or another workspace ends as `failed`: the server stores nothing.
  it.each([
    { consent: 'connected', allowed: true, variant: 'write_enabled', says: 'is allowed' },
    { consent: 'cancelled', allowed: false, variant: 'write_unchanged', says: 'was not allowed' },
    { consent: 'failed', allowed: false, variant: 'write_unchanged', says: 'was not allowed' },
  ])('says what a $consent return did', async ({ consent, allowed, variant, says }) => {
    const { harness } = await setup({
      lists: [[jira(allowed)]],
      query: `?tracker=jira_cloud&consent=${consent}`,
    });

    const notice = await harness.notice();
    expect(await notice?.text()).toContain(says);
    const host = document.querySelector('app-tracker-consent-notice app-inline-feedback');
    expect(host?.getAttribute('data-variant')).toBe(variant);
  });
});

describe('tracker card: withdraw issue creation', () => {
  const withdrawn = [[jira(true)], [jira(false, 'needs_reauth')]] as const;
  const withdrawButton = () => document.querySelector<HTMLElement>('[data-tracker-withdraw]');

  it('starts on Cancel, and Escape sends nothing and returns to the button', async () => {
    const { harness, card, withdrawWrite } = await setup({ lists: withdrawn });
    withdrawButton()?.focus();
    await press(await card('[data-tracker-withdraw]'));
    expect(await (await harness.dialogCancel()).isFocused()).toBe(true);

    const dialog = await harness.dialog();
    await dialog?.sendKeys(TestKey.ESCAPE);

    await vi.waitFor(() => expect(document.activeElement).toBe(withdrawButton()));
    expect(await harness.dialog()).toBeNull();
    expect(withdrawWrite).not.toHaveBeenCalled();
  });

  it('asks once, then shows the connection as it is and focuses the card', async () => {
    const { harness, card, text, withdrawWrite, announced } = await setup({ lists: withdrawn });
    // The web tsconfig's lib predates Promise.withResolvers.
    let finish: () => void = () => undefined;
    withdrawWrite.mockReturnValue(
      new Promise<void>((resolve) => {
        finish = resolve;
      }),
    );
    await press(await card('[data-tracker-withdraw]'));
    const confirm = await harness.dialogConfirm();
    await confirm.click();
    await confirm.click();
    expect(withdrawWrite).toHaveBeenCalledTimes(1);
    expect(await confirm.text()).toBe('Withdrawing…');

    finish();

    await vi.waitFor(async () => expect(await harness.dialog()).toBeNull());
    expect(await text('[data-tracker-state]')).toBe('Reconnect needed');
    expect(await text('[data-tracker-reauth]')).toContain('has to be authorised again');
    expect(await card('app-tracker-write-block')).toBeNull();
    expect(announced()).toContain('Jira Cloud: issue creation withdrawn.');
    await vi.waitFor(() =>
      expect(document.activeElement?.getAttribute('data-tracker-card')).toBe('jira_cloud'),
    );
  });

  it('keeps the message when narrowed, sends nothing, and sends once wide again', async () => {
    const { harness, card, desktop, withdrawWrite } = await setup({ lists: withdrawn });
    withdrawWrite.mockRejectedValueOnce(refused('network', 0, 'network'));
    withdrawWrite.mockResolvedValue();
    await press(await card('[data-tracker-withdraw]'));
    await (await harness.dialogConfirm()).click();
    expect(await (await harness.dialogError())?.text()).toContain('Could not confirm');

    desktop.set(false);
    const confirm = await harness.dialogConfirm();
    await confirm.click();

    expect(withdrawWrite).toHaveBeenCalledTimes(1);
    expect(await confirm.getAttribute('aria-disabled')).toBe('true');
    // Dimmed: aria-disabled alone leaves a button looking enabled.
    expect(await confirm.hasClass('aria-disabled:opacity-50')).toBe(true);
    const cancel = await harness.dialogCancel();
    expect(await cancel.hasClass('aria-disabled:opacity-50')).toBe(true);
    expect(await (await harness.dialog())?.text()).toContain('Use a wider screen to withdraw.');
    expect(await (await harness.dialogError())?.text()).toContain('Could not confirm');

    desktop.set(true);
    await (await harness.dialogConfirm()).click();

    await vi.waitFor(async () => expect(await harness.dialog()).toBeNull());
    expect(withdrawWrite).toHaveBeenCalledTimes(2);
    expect(withdrawWrite.mock.calls[1]?.[2]).toBe(withdrawWrite.mock.calls[0]?.[2]);
  });

  it.each([
    { kind: 'not_found', status: 404, code: 'not_found' },
    { kind: 'conflict', status: 409, code: 'tracker_reauth_required' },
  ] as const)(
    'keeps the changed connection on the card after a $kind withdraw',
    async ({ kind, status, code }) => {
      const { harness, card, text, withdrawWrite, announced } = await setup({ lists: withdrawn });
      withdrawWrite.mockRejectedValueOnce(refused(kind, status, code));
      await press(await card('[data-tracker-withdraw]'));
      await (await harness.dialogConfirm()).click();

      await vi.waitFor(async () => expect(await harness.dialog()).toBeNull());
      const said = 'The Jira Cloud connection changed. Check the card.';
      expect(await text('[data-tracker-changed]')).toContain(said);
      expect(announced()).toContain(said);
      // Only the page's live region announces it.
      expect(
        document.querySelector(
          '[data-tracker-changed] :is([role=alert], [role=status], [aria-live])',
        ),
      ).toBeNull();
    },
  );

  it('drops the changed sentence at the next press on the card', async () => {
    const { harness, card, withdrawWrite } = await setup({ lists: withdrawn });
    withdrawWrite.mockRejectedValueOnce(refused('conflict', 409, 'tracker_reauth_required'));
    await press(await card('[data-tracker-withdraw]'));
    await (await harness.dialogConfirm()).click();
    await vi.waitFor(async () => expect(await harness.dialog()).toBeNull());
    expect(document.querySelector('[data-tracker-changed]')).not.toBeNull();

    await press(await card('[data-tracker-disconnect]'));
    await vi.waitFor(() => expect(document.querySelector('[data-tracker-changed]')).toBeNull());
  });
});
