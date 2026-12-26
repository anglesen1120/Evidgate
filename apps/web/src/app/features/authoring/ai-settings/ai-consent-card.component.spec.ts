import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { HealingOptInPage, HealingOptInView } from '@evidgate/sdk';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { HealingOptInDataService } from '../../../core/data/healing-optin-data.service';
import { IdentityDataService } from '../../../core/data/identity-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AiConsentCardComponent } from './ai-consent-card.component';

class AiConsentHarness extends ComponentHarness {
  static hostSelector = 'app-ai-consent-card';
  private readonly root = this.documentRootLocatorFactory();
  readonly status = this.locatorFor('#ai-consent-status');
  readonly buttons = this.locatorForAll('button');
  readonly turnOn = this.locatorForOptional('[data-ai-consent-turn-on]');
  readonly withdraw = this.locatorForOptional('[data-ai-consent-withdraw]');
  readonly error = this.locatorForOptional('[data-ai-consent-error]');
  readonly retry = this.locatorFor('app-request-state button');
  readonly dialog = this.root.locatorForOptional('[data-ai-consent-dialog]');
  readonly reason = this.root.locatorFor('#ai-consent-withdraw-reason');
  readonly confirm = this.root.locatorFor('[data-ai-consent-confirm]');
  readonly cancel = this.root.locatorFor('[data-ai-consent-cancel]');

  async check(id: 'ai-consent-test-data' | 'ai-consent-sole'): Promise<void> {
    await (await this.locatorFor('#' + id)()).click();
  }
  async fact(name: 'provider' | 'mode' | 'who' | 'scope' | 'approved'): Promise<string | null> {
    const found = await this.locatorForOptional(`[data-ai-consent-${name}]`)();
    return found ? found.text() : null;
  }
  async text(): Promise<string> {
    return (await this.host()).text();
  }
}

const ME = 'me';
const PROVIDER = 'api.llm.example';

function row(
  state: HealingOptInView['state'],
  changes: Partial<HealingOptInView> = {},
): HealingOptInView {
  return {
    id: 'r1',
    provider: PROVIDER,
    state,
    scope: { all: true },
    requested_by: ME,
    requested_at: '2026-11-02T08:00:00Z',
    requested_expires_at: '2026-12-02T08:00:00Z',
    approved_by: null,
    approved_at: null,
    test_data_only_acknowledged: false,
    closed_by: null,
    closed_at: null,
    close_reason: null,
    revoked_by: null,
    revoked_at: null,
    revoke_reason: null,
    mode: 'two_person',
    ...changes,
  };
}

const soleActive = row('active', {
  approved_by: ME,
  approved_at: '2026-11-03T09:30:00Z',
  mode: 'sole_member',
});

function refusal(
  kind: ApiErrorKind,
  status: number,
  retryAfterSeconds: number | null = null,
  requestId: string | null = null,
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: 'x',
    message: 'server text',
    requestId,
    retryable: kind === 'network',
    details: [],
    retryAfterSeconds,
  });
}

describe('AiConsentCardComponent', () => {
  let page: HealingOptInPage;
  const grants = new Set<string>();
  const canMutate = signal(true);
  const data = { list: vi.fn(), request: vi.fn(), approve: vi.fn(), revoke: vi.fn() };

  beforeEach(() => {
    page = { items: [], next_cursor: null, sole_consent_available: true, provider: PROVIDER };
    grants.clear();
    grants.add('healing:triage').add('healing:configure');
    canMutate.set(true);
    vi.resetAllMocks();
    data.list.mockImplementation(() => Promise.resolve(page));
    data.request.mockImplementation(() => {
      page = { ...page, items: [row('requested')] };
      return Promise.resolve(page.items[0]);
    });
    data.approve.mockImplementation(() => {
      page = { ...page, items: [soleActive] };
      return Promise.resolve(soleActive);
    });
    data.revoke.mockImplementation(() => {
      const revoked = row('revoked');
      page = { ...page, items: [revoked] };
      return Promise.resolve(revoked);
    });
    TestBed.configureTestingModule({
      imports: [AiConsentCardComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: HealingOptInDataService, useValue: data },
        {
          provide: IdentityDataService,
          useValue: { getMyProfile: () => Promise.resolve({ id: ME }) },
        },
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'o1' }),
            currentProject: signal({ id: 'p1' }),
            has: (code: string) => grants.has(code),
          },
        },
        {
          provide: NarrowMutationPolicy,
          useValue: { canMutate, allowsMutation: () => canMutate() },
        },
      ],
    });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  async function mount() {
    const fixture = TestBed.createComponent(AiConsentCardComponent);
    document.body.append(fixture.nativeElement as HTMLElement);
    await fixture.whenStable();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, AiConsentHarness);
    return { fixture, harness };
  }

  async function acknowledge(harness: AiConsentHarness): Promise<void> {
    await harness.check('ai-consent-test-data');
    await harness.check('ai-consent-sole');
  }

  async function click(harness: AiConsentHarness): Promise<void> {
    await (await harness.turnOn())!.click();
  }

  const statusText = async (harness: AiConsentHarness) => (await harness.status()).text();

  it('shows the loading state and no action while the read is open', () => {
    data.list.mockReturnValue(new Promise(() => undefined));
    // An open read never stabilizes, so a harness would wait for ever: render once and look.
    const fixture = TestBed.createComponent(AiConsentCardComponent);
    fixture.detectChanges();
    const host = fixture.nativeElement as HTMLElement;
    expect(host.textContent).toContain('Loading AI consent');
    expect(host.querySelectorAll('button')).toHaveLength(0);
  });

  it('shows a failed read and reads again on retry', async () => {
    data.list.mockRejectedValueOnce(refusal('network', 0));
    const { harness } = await mount();
    expect(await statusText(harness)).toBe('');
    expect(await harness.text()).toContain('Manual authoring remains available.');
    await (await harness.retry()).click();
    expect(await statusText(harness)).toBe('AI is off');
    expect(data.list).toHaveBeenCalledTimes(2);
  });

  it('sends nothing and says who may look when the member holds no healing grant', async () => {
    grants.clear();
    const { harness } = await mount();
    expect(await statusText(harness)).toBe('Admins only');
    expect(await harness.text()).toContain('Only an administrator can see or change');
    expect(data.list).not.toHaveBeenCalled();
    expect(await harness.buttons()).toHaveLength(0);
  });

  it('offers no action when no provider is configured', async () => {
    page = { ...page, provider: null };
    const { harness } = await mount();
    expect(await statusText(harness)).toBe('Not configured');
    expect(await harness.text()).toContain('AI is not configured on this installation.');
    expect(await harness.buttons()).toHaveLength(0);
  });

  it('keeps the sole member button disabled until both statements are confirmed', async () => {
    const { harness } = await mount();
    expect(await harness.text()).toContain(PROVIDER);
    const button = (await harness.turnOn())!;
    expect(await button.getProperty('disabled')).toBe(true);
    await harness.check('ai-consent-test-data');
    expect(await button.getProperty('disabled')).toBe(true);
    await harness.check('ai-consent-sole');
    expect(await button.getProperty('disabled')).toBe(false);
  });

  it('requests, then approves with both acknowledgements, and reports AI on', async () => {
    const { harness } = await mount();
    await acknowledge(harness);
    await click(harness);
    expect(data.request.mock.calls[0]?.slice(0, 2)).toEqual([
      'o1',
      { provider: PROVIDER, scope: { all: true } },
    ]);
    expect(data.approve.mock.calls[0]?.slice(0, 3)).toEqual([
      'o1',
      'r1',
      { test_data_only_acknowledged: true, sole_member_acknowledged: true },
    ]);
    expect(data.request.mock.invocationCallOrder[0]).toBeLessThan(
      data.approve.mock.invocationCallOrder[0]!,
    );
    expect(await statusText(harness)).toBe('AI is on');
    expect(document.activeElement?.id).toBe('ai-consent-status');
  });

  it('approves the saved request when only the approval failed, under the same key', async () => {
    data.approve.mockRejectedValueOnce(refusal('network', 0));
    const { harness } = await mount();
    await acknowledge(harness);
    await click(harness);
    expect(await statusText(harness)).toBe('Awaiting approval');
    expect(await (await harness.error())!.text()).toContain('saved, but AI is not on yet');
    await click(harness);
    expect(data.request).toHaveBeenCalledTimes(1);
    expect(data.approve).toHaveBeenCalledTimes(2);
    expect(data.approve.mock.calls[1]?.[3]).toEqual(data.approve.mock.calls[0]?.[3]);
    expect(await statusText(harness)).toBe('AI is on');
  });

  it.each([
    ['its own', ME, { test_data_only_acknowledged: true, sole_member_acknowledged: true }],
    ['another member’s', 'gone', { test_data_only_acknowledged: true }],
  ])('approves %s waiting request instead of making a second one', async (_, requester, body) => {
    page = { ...page, items: [row('requested', { requested_by: requester })] };
    const { harness } = await mount();
    await harness.check('ai-consent-test-data');
    if (requester === ME) await harness.check('ai-consent-sole');
    await click(harness);
    expect(data.request).not.toHaveBeenCalled();
    expect(data.approve.mock.calls[0]?.slice(1, 3)).toEqual(['r1', body]);
  });

  it('asks nothing about being alone when another member made the request', async () => {
    page = { ...page, items: [row('requested', { requested_by: 'gone' })] };
    data.approve.mockRejectedValueOnce(refusal('forbidden', 403));
    const { harness } = await mount();
    expect(await harness.text()).toContain('Another member made the waiting request.');
    expect(await harness.text()).not.toContain('I am the only member');
    await harness.check('ai-consent-test-data');
    await click(harness);
    const failed = await (await harness.error())!.text();
    expect(failed).toContain('The server refused this.');
    expect(failed).not.toContain('Your request is saved');
  });

  it.each([
    ['active', row('active', { scope: { projects: ['p2'] } }), 'AI is off for this project'],
    ['active', row('active', { scope: { projects: ['p1'] } }), 'AI is on'],
  ])('reports an %s consent for this project by its scope (%#)', async (_, consent, label) => {
    page = { ...page, items: [consent] };
    const { harness } = await mount();
    expect(await statusText(harness)).toBe(label);
  });

  it('names selected projects on the button that approves a limited request', async () => {
    page = { ...page, items: [row('requested', { scope: { projects: ['p2'] } })] };
    const { harness } = await mount();
    expect(await (await harness.turnOn())!.text()).toContain(
      'Turn AI on for the selected projects',
    );
  });

  it.each([
    ['forbidden', 403, 'The server refused this.'],
    ['conflict', 409, 'The consent changed meanwhile.'],
  ] as const)('adds the cause when only the approval was %s', async (kind, status, cause) => {
    data.approve.mockRejectedValueOnce(refusal(kind, status));
    const { harness } = await mount();
    await acknowledge(harness);
    await click(harness);
    const failed = await (await harness.error())!.text();
    expect(failed).toContain('saved, but AI is not on yet');
    expect(failed).toContain(cause);
  });

  it('leaves the wait panel as the only retry when the server says to wait', async () => {
    data.request.mockRejectedValueOnce(refusal('rate_limited', 429, 30));
    const { harness } = await mount();
    await acknowledge(harness);
    await click(harness);
    expect(await (await harness.error())!.text()).toContain('Too many requests.');
    expect(await harness.turnOn()).toBeNull();
    expect(await harness.buttons()).toHaveLength(3); // two checkboxes and the panel's retry
  });

  it('drops the action and explains when another member joined meanwhile', async () => {
    data.approve.mockImplementationOnce(() => {
      page = { ...page, sole_consent_available: false };
      return Promise.reject(refusal('forbidden', 403));
    });
    const { harness } = await mount();
    await acknowledge(harness);
    await click(harness);
    expect(await harness.turnOn()).toBeNull();
    expect(await harness.text()).toContain('waiting for a second administrator');
    expect(await harness.error()).not.toBeNull();
    expect(document.activeElement?.id).toBe('ai-consent-status');
  });

  it.each([
    [true, [], 'one administrator requests consent and a different administrator approves it'],
    [false, [], 'An administrator must turn AI on'],
    [true, [row('requested')], 'waiting for a second administrator to approve it'],
    [false, [row('requested')], 'waiting for a second administrator to approve it'],
  ])(
    'states who must act and offers no button with several members (configure %s, rows %o)',
    async (configure, items, sentence) => {
      if (!configure) grants.delete('healing:configure');
      page = { ...page, sole_consent_available: false, items };
      const { harness } = await mount();
      expect(await harness.text()).toContain(sentence);
      expect(await harness.buttons()).toHaveLength(0);
    },
  );

  it('does not offer sole consent to a member who cannot configure', async () => {
    grants.delete('healing:configure');
    const { harness } = await mount();
    expect(await harness.turnOn()).toBeNull();
    expect(await harness.text()).toContain('An administrator must turn AI on');
  });

  it.each([
    ['rejected', 'The last request was rejected.'],
    ['expired', 'The last request expired.'],
    ['revoked', 'Consent was withdrawn.'],
  ] as const)('treats a %s row as not active and says so', async (state, note) => {
    page = { ...page, items: [row(state)] };
    const { harness } = await mount();
    expect(await statusText(harness)).toBe('AI is off');
    expect(await harness.text()).toContain(note);
    expect(await harness.turnOn()).not.toBeNull();
  });

  it('ignores consent given for a destination that is no longer configured', async () => {
    page = { ...page, items: [{ ...soleActive, provider: 'old.example' }] };
    const { harness } = await mount();
    expect(await statusText(harness)).toBe('AI is off');
  });

  it('describes an active consent and names only the current user', async () => {
    page = { ...page, items: [soleActive] };
    const { harness } = await mount();
    expect(await harness.fact('provider')).toBe(PROVIDER);
    expect(await harness.fact('mode')).toBe('By one member alone');
    expect(await harness.fact('who')).toBe('You');
    expect(await harness.fact('scope')).toBe('All projects');
    expect(await harness.fact('approved')).toContain('2026');
    expect(await harness.text()).not.toContain('r1');
  });

  it('names nobody else and states a consent limited to selected projects', async () => {
    page = {
      ...page,
      items: [
        row('active', {
          requested_by: 'a',
          approved_by: 'b',
          approved_at: '2026-11-03T09:30:00Z',
          scope: { projects: ['p2'] },
        }),
      ],
    };
    const { harness } = await mount();
    expect(await harness.fact('mode')).toBe('By two members');
    expect(await harness.fact('who')).toBeNull();
    expect(await harness.fact('scope')).toBe('Selected projects: 1, not this one');
  });

  it('withdraws only after a reason is given in the confirmation', async () => {
    page = { ...page, items: [soleActive] };
    const { harness } = await mount();
    await (await harness.withdraw())!.click();
    await (await harness.confirm()).click();
    expect(data.revoke).not.toHaveBeenCalled();
    expect(await (await harness.reason()).getAttribute('aria-invalid')).toBe('true');
    await (await harness.reason()).setInputValue('  Trial over  ');
    await (await harness.reason()).dispatchEvent('input');
    await (await harness.confirm()).click();
    expect(data.revoke.mock.calls[0]?.slice(0, 3)).toEqual(['o1', 'r1', { reason: 'Trial over' }]);
    expect(await statusText(harness)).toBe('AI is off');
    expect(await harness.dialog()).toBeNull();
    await vi.waitFor(() => expect(document.activeElement?.id).toBe('ai-consent-status'));
  });

  it('asks for both statements again after consent was given and withdrawn', async () => {
    const { harness } = await mount();
    await acknowledge(harness);
    await click(harness);
    await (await harness.withdraw())!.click();
    await (await harness.reason()).setInputValue('Trial over');
    await (await harness.reason()).dispatchEvent('input');
    await (await harness.confirm()).click();
    expect(await statusText(harness)).toBe('AI is off');
    expect(await (await harness.turnOn())!.getProperty('disabled')).toBe(true);
  });

  it('closes the confirmation when the screen turns narrow, without withdrawing', async () => {
    page = { ...page, items: [soleActive] };
    const { harness } = await mount();
    await (await harness.withdraw())!.click();
    expect(document.activeElement?.hasAttribute('data-ai-consent-cancel')).toBe(true);
    canMutate.set(false);
    expect(await harness.dialog()).toBeNull();
    expect(data.revoke).not.toHaveBeenCalled();
    await vi.waitFor(() => expect(document.activeElement?.id).toBe('ai-consent-status'));
  });

  it('keeps the dialog open with the refusal and keeps consent when cancelled', async () => {
    page = { ...page, items: [soleActive] };
    data.revoke.mockRejectedValue(refusal('unexpected', 500, null, 'req-9'));
    const { harness } = await mount();
    await (await harness.withdraw())!.click();
    await (await harness.reason()).setInputValue('Trial over');
    await (await harness.reason()).dispatchEvent('input');
    await (await harness.confirm()).click();
    expect(await (await harness.dialog())!.text()).toContain('The change was not made');
    expect(await (await harness.dialog())!.text()).toContain('Request ID: req-9');
    await (await harness.cancel()).click();
    expect(await harness.dialog()).toBeNull();
    expect(await statusText(harness)).toBe('AI is on');
    expect(await harness.error()).toBeNull();
  });

  it('offers no withdrawal without configure', async () => {
    grants.delete('healing:configure');
    page = { ...page, items: [soleActive] };
    const { harness } = await mount();
    expect(await statusText(harness)).toBe('AI is on');
    expect(await harness.withdraw()).toBeNull();
  });

  it.each([[[] as HealingOptInView[]], [[soleActive]]])(
    'keeps consent changes off a narrow screen',
    async (items) => {
      canMutate.set(false);
      page = { ...page, items };
      const { harness } = await mount();
      expect(await harness.buttons()).toHaveLength(0);
      expect(await harness.text()).toContain('Use a wider screen to change consent.');
    },
  );
});
