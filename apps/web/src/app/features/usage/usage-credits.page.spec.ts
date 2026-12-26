import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import {
  ChangeDetectionStrategy,
  Component,
  provideZonelessChangeDetection,
  signal,
  type WritableSignal,
} from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import type { AiCreditView } from '@evidgate/sdk';
import type { Mock } from 'vitest';

import { AiCreditDataService } from '../../core/data/ai-credit-data.service';
import { ApiRequestError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { TenantStore } from '../../core/session/tenant.store';
import { apiError } from '../../shared/testing/http-data.testing';
import { ENTRY_ACTIVE } from '../../shell/nav/entry-active';
import { UsageCreditsPage } from './usage-credits.page';

const MICRO = 1_000_000;
const PROJECT = { id: 'p-1', name: 'Storefront web' };

const VIEW: AiCreditView = {
  balance_micro: 1240 * MICRO,
  reserved_micro: 500_000,
  period_cap_micro: 2000 * MICRO,
  period_spent_micro: 637 * MICRO,
  period_start: '2026-12-01',
  unavailable_reason: null,
  usage: [
    { project_id: PROJECT.id, calls: 40, cost_micro: 500 * MICRO, unavailable_reason: null },
    { project_id: 'p-unknown', calls: 3, cost_micro: 4 * MICRO, unavailable_reason: null },
  ],
  usage_by_action: [
    { action: 'checklist', calls: 26, credits_micro: 312 * MICRO, unavailable_reason: null },
    { action: 'test_case', calls: 19, credits_micro: 284 * MICRO, unavailable_reason: null },
    { action: 'rebuild', calls: 0, credits_micro: 0, unavailable_reason: null },
    { action: 'translate', calls: 7, credits_micro: 41 * MICRO, unavailable_reason: null },
  ],
};

const NO_ACCOUNT: AiCreditView = {
  balance_micro: null,
  reserved_micro: null,
  period_cap_micro: null,
  period_spent_micro: null,
  period_start: null,
  unavailable_reason: 'no_ai_credit_account',
  usage: null,
  usage_by_action: null,
};

@Component({
  selector: 'app-spec-blank',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
class BlankPage {}

class UsagePageHarness extends ComponentHarness {
  static hostSelector = 'app-usage-credits-page';

  private readonly balance = this.locatorForOptional('[data-usage-balance]');
  private readonly actions = this.locatorForOptional('[data-usage-action]');
  private readonly projects = this.locatorForOptional('[data-usage-project]');
  readonly refresh = this.locatorFor('[data-usage-refresh]');
  readonly titleTile = this.locatorForOptional('[data-usage-title-tile] app-shell-icon');
  readonly bareTitleIcon = this.locatorForOptional('app-page-header h1 hlm-icon');
  private readonly refreshWait = this.locatorForOptional('[data-usage-refresh-wait]');

  async refreshWaitText(): Promise<string | null> {
    return (await this.refreshWait())?.text() ?? null;
  }
  readonly stale = this.locatorForOptional('[data-usage-stale]');
  readonly staleNote = this.locatorForOptional('[data-usage-stale-note]');
  readonly staleRetry = this.locatorFor('[data-usage-stale] button');
  readonly noAccount = this.locatorForOptional('[data-usage-no-account]');
  readonly exhausted = this.locatorForOptional('[data-usage-exhausted]');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly notFound = this.locatorForOptional('app-not-found-pattern');
  readonly retryAfter = this.locatorForOptional('app-retry-after');
  readonly errorPattern = this.locatorForOptional('app-error-pattern');
  readonly errorRetry = this.locatorForOptional('app-error-pattern button');

  async fact(id: string): Promise<string> {
    return (await this.locatorFor(`[data-credit-fact="${id}"] dd`)()).text();
  }

  async balanceText(): Promise<string | null> {
    return (await this.balance())?.text() ?? null;
  }

  async actionText(): Promise<string | null> {
    return (await this.actions())?.text() ?? null;
  }

  async projectText(): Promise<string | null> {
    return (await this.projects())?.text() ?? null;
  }
}

interface Setup {
  readonly read: Mock;
  readonly fixture: ComponentFixture<UsageCreditsPage>;
  readonly orgId: WritableSignal<string>;
}

function setUp(read: Mock, granted = true, openEntries: readonly string[] = []): Setup {
  const orgId = signal('o-1');
  TestBed.configureTestingModule({
    imports: [UsageCreditsPage],
    providers: [
      provideZonelessChangeDetection(),
      { provide: ENTRY_ACTIVE, useValue: (id: string) => openEntries.includes(id) },
      provideRouter([{ path: '**', component: BlankPage }]),
      { provide: AiCreditDataService, useValue: { read } },
      {
        provide: SessionStore,
        useValue: {
          has: () => granted,
          currentOrg: signal({ name: 'Lotus Commerce' }),
          projects: signal([PROJECT]),
        },
      },
      { provide: TenantStore, useValue: { orgId } },
    ],
  });
  return { read, orgId, fixture: TestBed.createComponent(UsageCreditsPage) };
}

async function harnessOf(setup: Setup): Promise<UsagePageHarness> {
  return TestbedHarnessEnvironment.harnessForFixture(setup.fixture, UsagePageHarness);
}

const serving = (view: AiCreditView) => vi.fn().mockResolvedValue(view);
const refusing = (error: ApiRequestError) => vi.fn().mockRejectedValue(error);

describe('UsageCreditsPage', () => {
  it('shows a loading state while the first read is in flight', () => {
    const setup = setUp(vi.fn().mockReturnValue(new Promise(() => undefined)));
    TestBed.tick();

    const root = setup.fixture.nativeElement as HTMLElement;
    expect(root.querySelector('app-loading-pattern')).not.toBeNull();
    expect(root.querySelector('[data-usage-section]')).toBeNull();
  });

  it('draws the header icon in the soft settings tile, not bare inside the title', async () => {
    const page = await harnessOf(setUp(vi.fn().mockResolvedValue(VIEW)));

    expect(await page.titleTile()).not.toBeNull();
    expect(await page.bareTitleIcon()).toBeNull();
  });

  it('shows the balance, held, spent, ceiling and UTC month as exact credits', async () => {
    const page = await harnessOf(setUp(serving(VIEW)));

    expect(await page.fact('balance')).toBe('1,240');
    expect(await page.fact('reserved')).toBe('0.5');
    expect(await page.fact('spent')).toBe('637');
    expect(await page.fact('ceiling')).toBe('2,000');
    expect(await page.fact('period')).toBe('Calendar month starting 12/1/2026 (UTC)');
    expect(await page.balanceText()).not.toContain('%');
    expect(await page.exhausted()).toBeNull();
  });

  it('lists checklist, test case and translate, and hides rebuild until it ran', async () => {
    const page = await harnessOf(setUp(serving(VIEW)));

    const actions = await page.actionText();
    expect(actions).toContain('Checklist');
    expect(actions).toContain('Test case');
    expect(actions).toContain('Translate');
    expect(actions).not.toContain('Rebuild');
  });

  it('lists rebuild once it has calls, and a translate with none stays at zero', async () => {
    const view: AiCreditView = {
      ...VIEW,
      usage_by_action: [
        { action: 'checklist', calls: 1, credits_micro: MICRO, unavailable_reason: null },
        { action: 'test_case', calls: 0, credits_micro: 0, unavailable_reason: null },
        { action: 'rebuild', calls: 2, credits_micro: 8 * MICRO, unavailable_reason: null },
        { action: 'translate', calls: 0, credits_micro: 0, unavailable_reason: null },
      ],
    };
    const page = await harnessOf(setUp(serving(view)));

    expect(await page.actionText()).toContain('Rebuild');
    expect(await page.actionText()).toContain('Translate');
  });

  const resultKinds = (calls: number): AiCreditView => ({
    ...VIEW,
    usage_by_action: [
      { action: 'release_summary', calls, credits_micro: 0, unavailable_reason: null },
      { action: 'failure_triage', calls, credits_micro: 0, unavailable_reason: null },
    ],
  });

  it('hides the run-result actions with no calls until their screens open', async () => {
    const page = await harnessOf(setUp(serving(resultKinds(0))));

    const actions = await page.actionText();
    expect(actions).not.toContain('Release summary');
    expect(actions).not.toContain('Failure triage');
  });

  it('names a run-result action that ran even while it is not offered', async () => {
    const page = await harnessOf(setUp(serving(resultKinds(3))));

    const actions = await page.actionText();
    expect(actions).toContain('Release summary');
    expect(actions).toContain('Failure triage');
    expect(actions).not.toContain('_');
  });

  it('lists the run-result actions at zero once their screens open', async () => {
    const page = await harnessOf(setUp(serving(resultKinds(0)), true, ['releases', 'runs']));

    const actions = await page.actionText();
    expect(actions).toContain('Release summary');
    expect(actions).toContain('Failure triage');
  });

  it('names known projects and shows the id of a project the app does not hold', async () => {
    const page = await harnessOf(setUp(serving(VIEW)));

    const projects = await page.projectText();
    expect(projects).toContain('Storefront web');
    expect(projects).toContain('p-unknown');
    expect(projects).not.toContain(PROJECT.id);
  });

  it('states why an unmetered action and project have no credit figure instead of zero', async () => {
    const view: AiCreditView = {
      ...VIEW,
      usage: [
        {
          project_id: PROJECT.id,
          calls: 4,
          cost_micro: null,
          unavailable_reason: 'unmetered_calls',
        },
      ],
      usage_by_action: [
        {
          action: 'checklist',
          calls: 4,
          credits_micro: null,
          unavailable_reason: 'unmetered_calls',
        },
      ],
    };
    const page = await harnessOf(setUp(serving(view)));

    expect(await page.actionText()).toContain('Unavailable: some calls have no settled credit');
    expect(await page.projectText()).toContain('Unavailable: some calls have no metered cost');
  });

  it('reads an organization without a credit account as unavailable, never as zero', async () => {
    const page = await harnessOf(setUp(serving(NO_ACCOUNT)));

    expect(await (await page.noAccount())?.text()).toContain('Balance unavailable');
    expect(await page.balanceText()).not.toContain('0');
    expect(await page.actionText()).toBeNull();
    expect(await page.projectText()).toBeNull();
  });

  it('shows a confirmed zero balance with the manual-authoring note and no ceiling', async () => {
    const page = await harnessOf(
      setUp(serving({ ...VIEW, balance_micro: 0, period_cap_micro: null })),
    );

    expect(await page.fact('balance')).toBe('0');
    expect(await page.fact('ceiling')).toBe('No ceiling set');
    expect(await (await page.exhausted())?.text()).toContain('manual authoring is still available');
  });

  it('says there is no usage in a period with no calls, keeping the zero rows', async () => {
    const view: AiCreditView = {
      ...VIEW,
      period_spent_micro: 0,
      usage: [],
      usage_by_action: [
        { action: 'checklist', calls: 0, credits_micro: 0, unavailable_reason: null },
      ],
    };
    const page = await harnessOf(setUp(serving(view)));

    expect(await page.projectText()).toContain('No usage in this period');
    expect(await page.actionText()).toContain('Checklist');
  });

  it('offers a retry after a failed first read and reads again', async () => {
    const failure = { ...apiError('unexpected', 500).error, retryable: true };
    const read = vi
      .fn()
      .mockRejectedValueOnce(new ApiRequestError(failure))
      .mockResolvedValueOnce(VIEW);
    const page = await harnessOf(setUp(read));
    expect(await page.errorPattern()).not.toBeNull();

    await (await page.errorRetry())?.click();

    expect(read).toHaveBeenCalledTimes(2);
    expect(await page.fact('balance')).toBe('1,240');
  });

  it('waits out a 429 before a retry can read again', async () => {
    const limited = {
      ...apiError('rate_limited', 429).error,
      retryable: true,
      retryAfterSeconds: 60,
    };
    const read = refusing(new ApiRequestError(limited));
    const page = await harnessOf(setUp(read));
    expect(await page.retryAfter()).not.toBeNull();

    await (await page.refresh()).click();

    expect(read).toHaveBeenCalledTimes(1);
    expect(await (await page.refresh()).getProperty<boolean>('disabled')).toBe(true);
    expect(await (await page.refresh()).getAttribute('aria-describedby')).toBe(
      'usage-refresh-wait',
    );
    expect(await page.refreshWaitText()).toBe('Refresh available after the wait');
  });

  it('keeps focus by the control when its own press is answered with a wait', async () => {
    const limited = {
      ...apiError('rate_limited', 429).error,
      retryable: true,
      retryAfterSeconds: 60,
    };
    const read = vi
      .fn()
      .mockResolvedValueOnce(VIEW)
      .mockRejectedValue(new ApiRequestError(limited));
    const setup = setUp(read);
    const page = await harnessOf(setup);
    document.body.append(setup.fixture.nativeElement as HTMLElement);
    const refresh = await page.refresh();
    await refresh.focus();

    await refresh.click();
    await setup.fixture.whenStable();

    expect(await refresh.getProperty<boolean>('disabled')).toBe(true);
    expect((document.activeElement as HTMLElement).id).toBe('usage-refresh-wait');
  });

  it('lands on the forbidden page and keeps no figure after a 403', async () => {
    const setup = setUp(refusing(apiError('forbidden', 403)));
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    const page = await harnessOf(setup);

    expect(await page.balanceText()).toBeNull();
    expect(navigate).toHaveBeenCalledWith('/forbidden', { replaceUrl: true });
  });

  it('renders not found for an organization the caller cannot see', async () => {
    const page = await harnessOf(setUp(refusing(apiError('not_found', 404))));

    expect(await page.notFound()).not.toBeNull();
    expect(await page.balanceText()).toBeNull();
  });

  it('keeps the values read before when a refresh fails, and says so', async () => {
    const read = vi.fn().mockResolvedValueOnce(VIEW).mockRejectedValueOnce(apiError('network', 0));
    const page = await harnessOf(setUp(read));
    expect(await page.stale()).toBeNull();

    await (await page.refresh()).click();

    expect(await page.stale()).not.toBeNull();
    expect(await page.fact('balance')).toBe('1,240');
  });

  it.each([
    ['429', apiError('rate_limited', 429)],
    ['503', apiError('unavailable', 503)],
  ])('says the values were read before while it waits out a %s refresh', async (_status, error) => {
    const failure = new ApiRequestError({ ...error.error, retryAfterSeconds: 60 });
    const read = vi.fn().mockResolvedValueOnce(VIEW).mockRejectedValueOnce(failure);
    const page = await harnessOf(setUp(read));
    expect(await page.staleNote()).toBeNull();

    await (await page.refresh()).click();

    expect(await (await page.staleNote())?.text()).toContain('These are the values read before.');
    expect(await page.retryAfter()).not.toBeNull();
    expect(await page.fact('balance')).toBe('1,240');
  });

  it('moves focus to the page heading when a retry from the stale notice recovers', async () => {
    const read = vi
      .fn()
      .mockResolvedValueOnce(VIEW)
      .mockRejectedValueOnce(apiError('network', 0))
      .mockResolvedValueOnce(VIEW);
    const setup = setUp(read);
    const root = setup.fixture.nativeElement as HTMLElement;
    document.body.append(root);
    const page = await harnessOf(setup);
    await (await page.refresh()).click();

    const retry = await page.staleRetry();
    await retry.focus();
    await retry.click();
    await setup.fixture.whenStable();

    expect(await page.stale()).toBeNull();
    expect(document.activeElement).toBe(root.querySelector('h1'));
    root.remove();
  });

  it('leaves focus on the stale retry when the retry fails again', async () => {
    const read = vi.fn().mockResolvedValueOnce(VIEW).mockRejectedValue(apiError('network', 0));
    const setup = setUp(read);
    const root = setup.fixture.nativeElement as HTMLElement;
    document.body.append(root);
    const page = await harnessOf(setup);
    await (await page.refresh()).click();

    const retry = await page.staleRetry();
    await retry.focus();
    await retry.click();
    await setup.fixture.whenStable();

    expect(read).toHaveBeenCalledTimes(3);
    expect(await (await page.staleRetry()).isFocused()).toBe(true);
    root.remove();
  });

  it('keeps no figure when a refresh finds the session gone', async () => {
    const read = vi
      .fn()
      .mockResolvedValueOnce(VIEW)
      .mockRejectedValueOnce(apiError('unauthenticated', 401));
    const page = await harnessOf(setUp(read));
    expect(await page.fact('balance')).toBe('1,240');

    await (await page.refresh()).click();

    expect(await page.balanceText()).toBeNull();
  });

  it('drops the figures of the previous organization when the organization changes', async () => {
    const read = vi
      .fn()
      .mockResolvedValueOnce(VIEW)
      .mockRejectedValueOnce(apiError('unexpected', 500));
    const setup = setUp(read);
    const page = await harnessOf(setup);
    expect(await page.fact('balance')).toBe('1,240');

    setup.orgId.set('o-2');

    expect(await page.balanceText()).toBeNull();
    expect(read).toHaveBeenLastCalledWith('o-2', expect.any(AbortSignal));
  });

  it('asks for nothing and shows the forbidden pattern without usage:read', async () => {
    const read = serving(VIEW);
    const page = await harnessOf(setUp(read, false));

    expect(await page.forbidden()).not.toBeNull();
    expect(read).not.toHaveBeenCalled();
  });
});
